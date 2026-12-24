// Batch jobs: renewal, expiration, fraud, payment and reserve processing.
// Each job is repeatable: it selects only work that is still due, and each item runs in its own
// transaction, so a rerun after a failure picks up where the last run stopped without double-processing.
// Every run writes a JobRun row (Running -> Succeeded, WithErrors or Failed) and an ErrorLog row per failed item.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class JobResult
    {
        public int RunId;
        public string JobName;
        public string Status;
        public int Processed;
        public int Failed;
        public int Skipped;
        public string Message;
    }

    public abstract class BatchJob
    {
        public abstract string Name { get; }
        public abstract string Description { get; }

        /// <summary>Returns the ids of items due on the as-of date.</summary>
        public abstract List<int> SelectWork(AppServices app, DateTime asOf);

        /// <summary>Processes one item; returns false when the item turned out not to need work (skipped).</summary>
        public abstract bool Process(AppServices app, Principal op, int id, DateTime asOf);
    }

    /// <summary>Quotes a renewal for in-force policies expiring within the lead time that have no renewal yet.</summary>
    public sealed class RenewalJob : BatchJob
    {
        public override string Name { get { return "Renewal"; } }
        public override string Description { get { return "Create renewal quotes for policies expiring within RenewalLeadDays"; } }

        public override List<int> SelectWork(AppServices app, DateTime asOf)
        {
            int lead = new Settings(app.Store).Int("RenewalLeadDays");
            List<int> ids = new List<int>();
            foreach (Policy p in app.Store.Find<Policy>(new Query().Eq("Status", Status.InForce)
                .Gt("ExpirationDate", asOf.Date).Le("ExpirationDate", asOf.Date.AddDays(lead)).Asc("ExpirationDate")))
            {
                if (!app.Store.Exists<Policy>(new Query().Eq("RenewalOfId", p.Id).Ne("Status", Status.Declined))) ids.Add(p.Id);
            }
            return ids;
        }

        public override bool Process(AppServices app, Principal op, int id, DateTime asOf)
        {
            if (app.Store.Exists<Policy>(new Query().Eq("RenewalOfId", id).Ne("Status", Status.Declined))) return false;
            app.Policies.Renew(op, id);
            return true;
        }
    }

    /// <summary>Marks in-force policies past their expiration date as Expired.</summary>
    public sealed class ExpirationJob : BatchJob
    {
        public override string Name { get { return "Expiration"; } }
        public override string Description { get { return "Expire in-force policies whose term has ended"; } }

        public override List<int> SelectWork(AppServices app, DateTime asOf)
        {
            List<int> ids = new List<int>();
            foreach (Policy p in app.Store.Find<Policy>(new Query().Eq("Status", Status.InForce).Le("ExpirationDate", asOf.Date).Asc("Id"))) ids.Add(p.Id);
            return ids;
        }

        public override bool Process(AppServices app, Principal op, int id, DateTime asOf)
        {
            return app.Policies.Expire(op, id);
        }
    }

    /// <summary>Rescores open claims and moves those at or above FraudReviewScore into the review queue.</summary>
    public sealed class FraudJob : BatchJob
    {
        public override string Name { get { return "Fraud"; } }
        public override string Description { get { return "Rescore open claims and flag them for fraud review"; } }

        public override List<int> SelectWork(AppServices app, DateTime asOf)
        {
            List<int> ids = new List<int>();
            foreach (Claim c in app.Store.Find<Claim>(new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened })
                .Eq("FraudStatus", FraudState.None).Asc("Id"))) ids.Add(c.Id);
            return ids;
        }

        public override bool Process(AppServices app, Principal op, int id, DateTime asOf)
        {
            return app.Claims.Rescore(op, id);
        }
    }

    /// <summary>
    /// Payment run: issues claim payments a person has approved, issues approved refunds, and marks unpaid
    /// invoices overdue (with a diary task). Approval itself is never automated.
    /// </summary>
    public sealed class PaymentJob : BatchJob
    {
        private const int OverdueSweepId = 0;

        public override string Name { get { return "Payment"; } }
        public override string Description { get { return "Issue approved claim payments and refunds; mark overdue invoices"; } }

        public override List<int> SelectWork(AppServices app, DateTime asOf)
        {
            List<int> ids = new List<int>();
            foreach (ClaimPayment p in app.Store.Find<ClaimPayment>(new Query().Eq("Status", Status.Approved).Asc("Id"))) ids.Add(p.Id);
            foreach (Refund r in app.Store.Find<Refund>(new Query().Eq("Status", Status.Approved).Asc("Id"))) ids.Add(-r.Id);
            ids.Add(OverdueSweepId);
            return ids;
        }

        /// <summary>Positive ids are claim payments, negative ids are refunds, zero is the overdue sweep.</summary>
        public override bool Process(AppServices app, Principal op, int id, DateTime asOf)
        {
            if (id == OverdueSweepId) return app.Billing.MarkOverdue(op, asOf) > 0;
            if (id > 0)
            {
                ClaimPayment p = app.Store.Require<ClaimPayment>(id);
                if (p.Status != Status.Approved) return false;
                app.Claims.IssuePayment(op, id);
                return true;
            }
            Refund r = app.Store.Require<Refund>(-id);
            if (r.Status != Status.Approved) return false;
            app.Billing.IssueRefund(op, -id);
            return true;
        }
    }

    /// <summary>Raises reserves on open claims that fall below MinimumOpenReserve.</summary>
    public sealed class ReserveJob : BatchJob
    {
        public override string Name { get { return "Reserve"; } }
        public override string Description { get { return "Top up open-claim reserves below MinimumOpenReserve"; } }

        public override List<int> SelectWork(AppServices app, DateTime asOf)
        {
            decimal minimum = new Settings(app.Store).Decimal("MinimumOpenReserve");
            List<int> ids = new List<int>();
            foreach (Claim c in app.Store.Find<Claim>(new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened })
                .Lt("TotalReserve", minimum).Asc("Id"))) ids.Add(c.Id);
            return ids;
        }

        public override bool Process(AppServices app, Principal op, int id, DateTime asOf)
        {
            decimal minimum = new Settings(app.Store).Decimal("MinimumOpenReserve");
            Claim c = app.Store.Require<Claim>(id);
            if (c.TotalReserve >= minimum) return false;
            app.Claims.ChangeReserve(op, id, "Indemnity", minimum - c.TotalReserve, "Automatic top-up to minimum open reserve");
            return true;
        }
    }

    public sealed class BatchRunner
    {
        public const string SystemLogin = "batch-operator";
        /// <summary>Finished-run status when some items failed but the run itself completed.</summary>
        public const string WithErrors = "WithErrors";
        public static readonly string[] JobOrder = { "Expiration", "Renewal", "Fraud", "Reserve", "Payment" };

        private readonly AppServices app;
        private readonly Dictionary<string, BatchJob> jobs = new Dictionary<string, BatchJob>(StringComparer.OrdinalIgnoreCase);

        public BatchRunner(AppServices app)
        {
            this.app = app;
            Register(new ExpirationJob());
            Register(new RenewalJob());
            Register(new FraudJob());
            Register(new ReserveJob());
            Register(new PaymentJob());
        }

        private void Register(BatchJob job) { jobs[job.Name] = job; }

        public ICollection<BatchJob> Jobs { get { return jobs.Values; } }

        public BatchJob Find(string name)
        {
            BatchJob job;
            if (!jobs.TryGetValue(name ?? string.Empty, out job))
            {
                throw new ValidationException(new string[] { "Unknown job " + name + "; expected one of " + string.Join(", ", JobOrder) });
            }
            return job;
        }

        /// <summary>
        /// The principal jobs run as. It must be an active user holding the Operator role, so an administrator can
        /// stop batch processing by deactivating that account. The ClaimsManager role is added because the reserve
        /// job raises reserves above the adjuster limit (authorised by configuration, recorded in the audit trail).
        /// </summary>
        public Principal OperatorPrincipal()
        {
            AppUser u = app.Store.First<AppUser>(new Query().Eq("LoginName", SystemLogin));
            if (u == null || !u.Active) throw new AccessDeniedException("Batch account " + SystemLogin + " is missing or inactive");
            Principal p = new Principal();
            p.UserId = u.Id;
            p.LoginName = u.LoginName;
            p.DisplayName = u.DisplayName;
            foreach (UserRole r in app.Store.Find<UserRole>(new Query().Eq("UserId", u.Id))) p.Roles.Add(r.Role);
            if (!p.IsInRole(Roles.Operator)) throw new AccessDeniedException("Batch account " + SystemLogin + " does not hold the Operator role");
            p.Roles.Add(Roles.ClaimsManager);
            return p;
        }

        /// <summary>Runs a job when started by a signed-in operator from the Operations web part.</summary>
        public JobResult Run(Principal caller, string jobName, DateTime asOf)
        {
            Authorization.Require(caller, Roles.Operator);
            return Execute(Find(jobName), OperatorPrincipal(), asOf, caller.LoginName);
        }

        /// <summary>Runs a job from the timer job or command-line runner (no interactive user).</summary>
        public JobResult RunScheduled(string jobName, DateTime asOf, string startedBy)
        {
            return Execute(Find(jobName), OperatorPrincipal(), asOf, startedBy);
        }

        public List<JobResult> RunAll(DateTime asOf, string startedBy)
        {
            List<JobResult> results = new List<JobResult>();
            foreach (string name in JobOrder) results.Add(RunScheduled(name, asOf, startedBy));
            return results;
        }

        private JobResult Execute(BatchJob job, Principal op, DateTime asOf, string startedBy)
        {
            if (app.Store.Exists<JobRun>(new Query().Eq("JobName", job.Name).Eq("Status", Status.Running)))
            {
                throw new BusinessRuleException("Job " + job.Name + " is already running; if a previous run crashed, mark it failed first");
            }
            JobRun run = new JobRun();
            run.JobName = job.Name;
            run.StartedOn = app.Clock.Now;
            run.Status = Status.Running;
            run.AsOfDate = asOf.Date;
            run.StartedBy = Text.Truncate(startedBy ?? SystemLogin, 100);
            app.Store.Insert(run);

            JobResult result = new JobResult();
            result.RunId = run.Id;
            result.JobName = job.Name;
            List<string> firstErrors = new List<string>();
            try
            {
                foreach (int id in job.SelectWork(app, asOf))
                {
                    try
                    {
                        if (job.Process(app, op, id, asOf)) result.Processed++;
                        else result.Skipped++;
                    }
                    catch (PropertyInsuranceException ex)
                    {
                        result.Failed++;
                        if (firstErrors.Count < 3) firstErrors.Add("#" + id + ": " + ex.Message);
                        app.Errors.Log("Job." + job.Name, "Item " + id + ": " + ex.Message, op.LoginName, run.Id.ToString());
                    }
                }
                result.Status = result.Failed == 0 ? Status.Succeeded : WithErrors;
                result.Message = "Processed " + result.Processed + ", skipped " + result.Skipped + ", failed " + result.Failed
                    + (firstErrors.Count > 0 ? ". " + string.Join(" | ", firstErrors.ToArray()) : string.Empty);
            }
            catch (Exception ex)
            {
                // Selection or infrastructure failure: record it and rethrow so the scheduler sees the failure too.
                result.Status = Status.Failed;
                result.Message = ex.GetType().Name + ": " + ex.Message;
                app.Errors.Log("Job." + job.Name, result.Message, op.LoginName, run.Id.ToString());
                Finish(run, result);
                throw;
            }
            Finish(run, result);
            return result;
        }

        private void Finish(JobRun run, JobResult result)
        {
            JobRun current = app.Store.Require<JobRun>(run.Id);
            current.FinishedOn = app.Clock.Now;
            current.Status = result.Status;
            current.Processed = result.Processed;
            current.Failed = result.Failed;
            current.Message = Text.Truncate(result.Message, 400);
            app.Store.Update(current);
            app.Audit.Record(run.StartedBy, "Job." + run.JobName, "JobRun", run.Id, result.Status == Status.Failed ? "Failed" : "OK", current.Message);
        }

        /// <summary>Operator action after a crash: a run stuck in Running blocks the job until marked failed.</summary>
        public void MarkStuckRunFailed(Principal caller, int runId)
        {
            Authorization.Require(caller, Roles.Operator);
            JobRun run = app.Store.Require<JobRun>(runId);
            if (run.Status != Status.Running) throw new BusinessRuleException("Run " + runId + " is not running");
            run.Status = Status.Failed;
            run.FinishedOn = app.Clock.Now;
            run.Message = "Marked failed by " + caller.LoginName;
            app.Store.Update(run);
            app.Audit.Record(caller.LoginName, "JobMarkFailed", "JobRun", runId, "OK", run.JobName);
        }
    }
}
