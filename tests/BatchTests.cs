// Batch jobs (renewal, expiration, fraud, payment, reserve), their failure modes, transactional rollback through the
// MemoryStore BeforeWrite hook, and lost-update / double-submit protection. All of this runs against MemoryStore.
using System;
using System.Collections.Generic;
using PropertyInsurance.Core;
using PropertyInsurance.Tools;

namespace PropertyInsurance.Tests
{
    public static class BatchTests
    {
        private static int Rows<E>(Fx fx, string column, object value) where E : Entity, new()
        {
            return fx.Store.Count<E>(new Query().Eq(column, value));
        }

        /// <summary>Names of tables whose row count differs between two snapshots (audit and error logs are ignored).</summary>
        private static string Changed(Dictionary<string, int> before, Dictionary<string, int> after)
        {
            List<string> changed = new List<string>();
            foreach (KeyValuePair<string, int> kv in before)
            {
                if (kv.Key == "AuditEntry" || kv.Key == "ErrorLog") continue;
                if (after[kv.Key] != kv.Value) changed.Add(kv.Key + " " + kv.Value + "->" + after[kv.Key]);
            }
            return string.Join(", ", changed.ToArray());
        }

        public static void Jobs()
        {
            using (Fx fx = new Fx())
            {
                // Expiration: two in-force policies past their term expire, a quote does not, and a rerun finds nothing.
                int p1 = fx.BoundPolicy(1, -20);
                int p2 = fx.BoundPolicy(4, -10);
                int quote = fx.QuotedPolicy(0);
                fx.Clock.AdvanceDays(400);
                JobResult r = fx.App.Batch.Run(fx.Oper, "Expiration", fx.Today);
                T.Equal("expiration status", Status.Succeeded, r.Status);
                T.Equal("expiration processed", 2, r.Processed);
                T.Equal("expiration failed", 0, r.Failed);
                T.Equal("expiration message", "Processed 2, skipped 0, failed 0", r.Message);
                T.Equal("policy 1 expired", Status.Expired, fx.Store.Get<Policy>(p1).Status);
                T.Equal("policy 2 expired", Status.Expired, fx.Store.Get<Policy>(p2).Status);
                T.Equal("quote untouched", Status.Quoted, fx.Store.Get<Policy>(quote).Status);
                JobRun run = fx.Store.Get<JobRun>(r.RunId);
                T.Equal("run row status", Status.Succeeded, run.Status);
                T.Check("run row finished", run.FinishedOn.HasValue);
                T.Equal("run started by the operator", "oper1", run.StartedBy);
                T.Equal("audit row for the run", 1, Rows<AuditEntry>(fx, "Action", "Job.Expiration"));
                JobResult again = fx.App.Batch.Run(fx.Oper, "Expiration", fx.Today);
                T.Equal("expiration is repeatable: nothing left", 0, again.Processed);
                T.Equal("two run rows now", 2, Rows<JobRun>(fx, "JobName", "Expiration"));
                T.Equal("job name is case-insensitive", "Expiration", fx.App.Batch.Run(fx.Oper, "expiration", fx.Today).JobName);
            }

            using (Fx fx = new Fx())
            {
                // Renewal: only policies inside the 60-day lead time and without a renewal get a quote.
                int due = fx.BoundPolicy(1, -20);
                int later = fx.BoundPolicy(1, 0);
                fx.Clock.AdvanceDays(290);
                JobResult r = fx.App.Batch.Run(fx.Oper, "Renewal", fx.Today);
                T.Equal("renewal processed", 1, r.Processed);
                T.Equal("renewal status", Status.Succeeded, r.Status);
                Policy prior = fx.Store.Get<Policy>(due);
                Policy renewal = fx.Store.First<Policy>(new Query().Eq("RenewalOfId", due));
                T.Check("renewal quote exists", renewal != null);
                if (renewal != null)
                {
                    T.Equal("renewal is a quote", Status.Quoted, renewal.Status);
                    T.Equal("renewal starts when the prior term ends", prior.ExpirationDate, renewal.EffectiveDate);
                    T.Equal("renewal created by the batch account", BatchRunner.SystemLogin, renewal.CreatedBy);
                }
                T.Equal("policy outside the lead time is not renewed", 0, Rows<Policy>(fx, "RenewalOfId", later));
                T.Equal("renewal rerun creates nothing", 0, fx.App.Batch.Run(fx.Oper, "Renewal", fx.Today).Processed);
                T.Equal("still one renewal", 1, Rows<Policy>(fx, "RenewalOfId", due));
            }

            using (Fx fx = new Fx())
            {
                // Fraud: three claims on one policy; only the one with a large reserve crosses the review score.
                int policy = fx.BoundPolicy(1, -20);
                int a = fx.NewClaim(policy, -10, "Water");
                int b = fx.NewClaim(policy, -9, "Hail");
                int c = fx.NewClaim(policy, -8, "Wind");
                T.Equal("claim a scored at creation", 25, fx.Store.Get<Claim>(a).FraudScore);
                T.Equal("claim c scored with two prior claims", 45, fx.Store.Get<Claim>(c).FraudScore);
                fx.App.Claims.ChangeReserve(fx.Cm, c, "Indemnity", 150000m, "Large loss estimate");
                JobResult r = fx.App.Batch.Run(fx.Oper, "Fraud", fx.Today);
                T.Equal("fraud processed (flagged)", 1, r.Processed);
                T.Equal("fraud skipped (rescored, not flagged)", 2, r.Skipped);
                Claim flagged = fx.Store.Get<Claim>(c);
                T.Equal("flagged score", 65, flagged.FraudScore);
                T.Equal("flagged status", FraudState.Review, flagged.FraudStatus);
                T.Equal("claim a rescored", 45, fx.Store.Get<Claim>(a).FraudScore);
                T.Equal("claim b not flagged", FraudState.None, fx.Store.Get<Claim>(b).FraudStatus);
                JobResult again = fx.App.Batch.Run(fx.Oper, "Fraud", fx.Today);
                T.Equal("fraud rerun does not flag again", 0, again.Processed);
                T.Equal("fraud rerun skips the two unflagged claims", 2, again.Skipped);
                T.Equal("one claim in the review queue", 1, fx.App.Claims.FraudQueue(fx.Cm).Count);
            }

            using (Fx fx = new Fx())
            {
                // Reserve: a claim reduced below the minimum open reserve (1,000.00) is topped up, others are left alone.
                int low = fx.MakeClaim();
                int fine = fx.MakeClaim();
                fx.App.Claims.ChangeReserve(fx.Adj, low, "Indemnity", -1800m, "Reduce for test");
                T.Equal("claim reduced to 700", 700m, fx.Store.Get<Claim>(low).TotalReserve);
                JobResult r = fx.App.Batch.Run(fx.Oper, "Reserve", fx.Today);
                T.Equal("reserve processed", 1, r.Processed);
                T.Equal("topped up to the minimum", 1000m, fx.Store.Get<Claim>(low).TotalReserve);
                T.Equal("other claim untouched", 2500m, fx.Store.Get<Claim>(fine).TotalReserve);
                Reserve last = fx.Store.First<Reserve>(new Query().Eq("ClaimId", low).Desc("Id"));
                T.Equal("ledger shows the top-up", 300m, last.Change);
                T.Check("ledger reason says automatic", last.Reason.StartsWith("Automatic"));
                T.Equal("three ledger rows", 3, Rows<Reserve>(fx, "ClaimId", low));
                T.Equal("reserve rerun does nothing", 0, fx.App.Batch.Run(fx.Oper, "Reserve", fx.Today).Processed);
            }

            using (Fx fx = new Fx())
            {
                // Payment: issues the approved claim payment and the approved refund, leaves a pending payment alone,
                // and marks the unpaid invoice overdue with a diary task.
                int claim = fx.MakeClaim();
                int claimPolicy = fx.Store.Get<Claim>(claim).PolicyId;
                int approved = fx.App.Claims.RequestPayment(fx.Adj, claim, "Synthetic Payee", "Indemnity", 100m);
                fx.App.Claims.ApprovePayment(fx.Adj2, approved);
                int pending = fx.App.Claims.RequestPayment(fx.Adj, claim, "Other Payee", "Indemnity", 50m);
                int paidPolicy = fx.BoundPolicy(1, -20);
                Invoice inv = fx.FirstInvoice(paidPolicy);
                fx.App.Billing.RecordPayment(fx.Bill, inv.Id, inv.Amount, "Check", "REF-1");
                int refund = fx.App.Billing.RequestRefund(fx.Bill, paidPolicy, 100m, "Overpayment test");
                fx.App.Billing.ApproveRefund(fx.Bill, refund);

                JobResult r = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("payment run status", Status.Succeeded, r.Status);
                T.Equal("payment processed: claim payment, refund, overdue sweep", 3, r.Processed);
                T.Equal("payment failed", 0, r.Failed);
                T.Equal("claim payment issued", Status.Issued, fx.Store.Get<ClaimPayment>(approved).Status);
                T.Check("issued date recorded", fx.Store.Get<ClaimPayment>(approved).IssuedOn.HasValue);
                T.Equal("pending payment untouched", Status.Pending, fx.Store.Get<ClaimPayment>(pending).Status);
                T.Equal("claim paid total", 100m, fx.Store.Get<Claim>(claim).TotalPaid);
                T.Equal("refund issued", Status.Issued, fx.Store.Get<Refund>(refund).Status);
                T.Equal("unpaid invoice overdue", Status.Overdue, fx.FirstInvoice(claimPolicy).Status);
                T.Equal("paid invoice stays paid", Status.Paid, fx.FirstInvoice(paidPolicy).Status);
                T.Equal("diary task for the overdue invoice", 1, Rows<TaskItem>(fx, "EntityType", "Invoice"));
                TaskItem task = fx.Store.First<TaskItem>(new Query().Eq("EntityType", "Invoice"));
                T.Equal("task assigned to the configured assignee", "billing1", task.AssignedTo);
                T.Check("task is a diary entry", task.IsDiary);

                JobResult again = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("payment rerun processes nothing", 0, again.Processed);
                T.Equal("payment rerun skips the sweep", 1, again.Skipped);
                T.Equal("no second task", 1, Rows<TaskItem>(fx, "EntityType", "Invoice"));
                T.Equal("claim paid total unchanged", 100m, fx.Store.Get<Claim>(claim).TotalPaid);
            }

            using (Fx fx = new Fx())
            {
                // RunAll: every job, in the documented order, started by the scheduler.
                List<JobResult> all = fx.App.Batch.RunAll(fx.Today, "scheduler-test");
                T.Equal("five jobs", 5, all.Count);
                for (int i = 0; i < BatchRunner.JobOrder.Length; i++)
                {
                    T.Equal("job " + i + " order", BatchRunner.JobOrder[i], all[i].JobName);
                    T.Equal(all[i].JobName + " succeeded", Status.Succeeded, all[i].Status);
                }
                T.Equal("five run rows", 5, fx.Store.Count<JobRun>(new Query()));
                T.Equal("all started by the scheduler", 5, Rows<JobRun>(fx, "StartedBy", "scheduler-test"));
                T.Equal("job report has the runs", 5, fx.App.Reports.Jobs(fx.Oper, null).Rows.Count);
                T.Equal("job report filters", 1, fx.App.Reports.Jobs(fx.Oper, "Fraud").Rows.Count);
                T.Equal("admin job view", 5, fx.App.Admin.JobRuns(fx.Auditor, null, 50).Count);
            }
        }

        public static void FailureModes()
        {
            using (Fx fx = new Fx())
            {
                BatchRunner b = fx.App.Batch;
                T.Expect<AccessDeniedException>("an adjuster cannot run a job", () => b.Run(fx.Adj, "Fraud", fx.Today));
                T.Expect<AccessDeniedException>("an underwriter cannot run a job", () => b.Run(fx.Uw, "Fraud", fx.Today));
                T.Expect<ValidationException>("unknown job", "Unknown job", () => b.Run(fx.Oper, "Mystery", fx.Today));
                T.Expect<ValidationException>("blank job", "Unknown job", () => b.Run(fx.Oper, null, fx.Today));
                T.Equal("refused runs leave no run rows", 0, fx.Store.Count<JobRun>(new Query()));

                // The batch account can be switched off by an administrator.
                fx.App.Admin.SetActive(fx.Admin, fx.BatchUserId, false);
                T.Expect<AccessDeniedException>("inactive batch account", "missing or inactive", () => b.Run(fx.Oper, "Fraud", fx.Today));
                T.Expect<AccessDeniedException>("inactive batch account (scheduler)", "missing or inactive", () => b.RunScheduled("Fraud", fx.Today, "scheduler-test"));
                T.Equal("no run row for the refused run", 0, fx.Store.Count<JobRun>(new Query()));
                fx.App.Admin.SetActive(fx.Admin, fx.BatchUserId, true);
                fx.App.Admin.SetRoles(fx.Admin, fx.BatchUserId, new string[] { Roles.Agent });
                T.Expect<AccessDeniedException>("batch account without the Operator role", "Operator role", () => b.Run(fx.Oper, "Fraud", fx.Today));
                fx.App.Admin.SetRoles(fx.Admin, fx.BatchUserId, new string[] { Roles.Operator });
                T.Equal("job runs again once restored", Status.Succeeded, b.Run(fx.Oper, "Fraud", fx.Today).Status);

                // A run left in Running state blocks only its own job until an operator marks it failed.
                JobRun stuck = new JobRun();
                stuck.JobName = "Reserve"; stuck.StartedOn = fx.Clock.Now; stuck.Status = Status.Running; stuck.AsOfDate = fx.Today; stuck.StartedBy = "crash-test";
                int stuckId = fx.Store.Insert(stuck);
                T.Expect<BusinessRuleException>("job already running", "already running", () => b.Run(fx.Oper, "Reserve", fx.Today));
                T.Expect<BusinessRuleException>("job already running (scheduler)", "already running", () => b.RunScheduled("Reserve", fx.Today, "scheduler-test"));
                T.Equal("another job is not blocked", Status.Succeeded, b.Run(fx.Oper, "Expiration", fx.Today).Status);
                T.Expect<AccessDeniedException>("only operators can mark a run failed", () => b.MarkStuckRunFailed(fx.Adj, stuckId));
                b.MarkStuckRunFailed(fx.Oper, stuckId);
                JobRun marked = fx.Store.Get<JobRun>(stuckId);
                T.Equal("marked failed", Status.Failed, marked.Status);
                T.Check("marked failed message names the operator", marked.Message.Contains("oper1"));
                T.Check("finish time recorded", marked.FinishedOn.HasValue);
                T.Expect<BusinessRuleException>("a finished run cannot be marked again", "is not running", () => b.MarkStuckRunFailed(fx.Oper, stuckId));
                T.Equal("audit row for the manual mark", 1, Rows<AuditEntry>(fx, "Action", "JobMarkFailed"));
                T.Equal("job runs after the mark", Status.Succeeded, b.Run(fx.Oper, "Reserve", fx.Today).Status);
            }

            using (Fx fx = new Fx())
            {
                // One bad item must not stop the run or the other items, and a later run completes it once the cause is fixed.
                int badClaim = fx.MakeClaim();
                int bad = fx.App.Claims.RequestPayment(fx.Adj, badClaim, "Synthetic Payee", "Indemnity", 500m);
                fx.App.Claims.ApprovePayment(fx.Adj2, bad);
                fx.App.Claims.ChangeReserve(fx.Cm, badClaim, "Indemnity", -2300m, "Lowered after approval");
                int goodClaim = fx.MakeClaim();
                int good = fx.App.Claims.RequestPayment(fx.Adj, goodClaim, "Synthetic Payee", "Indemnity", 100m);
                fx.App.Claims.ApprovePayment(fx.Adj2, good);

                JobResult r = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("run finishes with errors", BatchRunner.WithErrors, r.Status);
                T.Equal("one item failed", 1, r.Failed);
                T.Equal("the good payment and the overdue sweep were processed", 2, r.Processed);
                T.Check("message names the cause", r.Message.Contains("exceeds the outstanding reserve"));
                T.Equal("good payment issued", Status.Issued, fx.Store.Get<ClaimPayment>(good).Status);
                T.Equal("bad payment still approved", Status.Approved, fx.Store.Get<ClaimPayment>(bad).Status);
                T.Equal("bad claim not paid", 0m, fx.Store.Get<Claim>(badClaim).TotalPaid);
                T.Equal("run row records the failure", BatchRunner.WithErrors, fx.Store.Get<JobRun>(r.RunId).Status);
                T.Equal("failure count on the run row", 1, fx.Store.Get<JobRun>(r.RunId).Failed);
                T.Equal("error log row", 1, Rows<ErrorLog>(fx, "Source", "Job.Payment"));
                T.Equal("error log is visible to an operator", 1, fx.App.Admin.Errors(fx.Oper, 50).Count);

                JobResult second = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("second run fails the same item again", 1, second.Failed);
                T.Equal("second run issues nothing twice", 0, second.Processed);
                T.Equal("good claim paid once", 100m, fx.Store.Get<Claim>(goodClaim).TotalPaid);

                fx.App.Claims.ChangeReserve(fx.Cm, badClaim, "Indemnity", 1000m, "Reserve restored");
                JobResult third = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("third run succeeds", Status.Succeeded, third.Status);
                T.Equal("third run issued the held payment", 1, third.Processed);
                T.Equal("held payment issued", Status.Issued, fx.Store.Get<ClaimPayment>(bad).Status);
                T.Equal("held claim paid", 500m, fx.Store.Get<Claim>(badClaim).TotalPaid);
            }

            using (Fx fx = new Fx())
            {
                // An infrastructure failure (not a business error) fails the run, is logged and is re-thrown.
                int policy = fx.BoundPolicy(1, -20);
                fx.Clock.AdvanceDays(400);
                fx.Store.BeforeWrite = delegate(string op, Type t)
                {
                    if (op == "Update" && t == typeof(Policy)) throw new InvalidOperationException("simulated infrastructure failure");
                };
                T.Expect<InvalidOperationException>("infrastructure failure is re-thrown", "simulated", () => fx.App.Batch.Run(fx.Oper, "Expiration", fx.Today));
                fx.Store.BeforeWrite = null;
                JobRun run = fx.Store.First<JobRun>(new Query().Eq("JobName", "Expiration"));
                T.Equal("run marked failed", Status.Failed, run.Status);
                T.Check("failure message names the exception", run.Message.StartsWith("InvalidOperationException"));
                T.Check("finish time recorded", run.FinishedOn.HasValue);
                T.Equal("error logged", 1, Rows<ErrorLog>(fx, "Source", "Job.Expiration"));
                T.Equal("audit outcome Failed", "Failed", fx.Store.First<AuditEntry>(new Query().Eq("Action", "Job.Expiration")).Outcome);
                T.Equal("policy unchanged", Status.InForce, fx.Store.Get<Policy>(policy).Status);
                JobResult retry = fx.App.Batch.Run(fx.Oper, "Expiration", fx.Today);
                T.Equal("retry succeeds", Status.Succeeded, retry.Status);
                T.Equal("retry expires the policy", 1, retry.Processed);
                T.Equal("two run rows", 2, Rows<JobRun>(fx, "JobName", "Expiration"));
            }
        }

        public static void Rollback()
        {
            using (Fx fx = new Fx())
            {
                // Bind writes a plan, invoices, commission, transaction and cession rows. A failure part-way through must undo all of it.
                fx.AddTreaty("TR-RB", 0.40m, 100000m, 500000m);
                int a = fx.QuotedPolicy(-20);
                int b = fx.QuotedPolicy(-20);
                int writes = 0;
                fx.Store.BeforeWrite = delegate(string op, Type t) { writes++; };
                fx.App.Policies.Bind(fx.Agent, a, 4);
                fx.Store.BeforeWrite = null;
                T.Check("a four-installment bind writes many rows", writes >= 6);
                int failAt = writes / 2;

                Dictionary<string, int> before = DemoGuard.RowCounts(fx.Store);
                Policy policyBefore = fx.Store.Get<Policy>(b);
                int seen = 0;
                fx.Store.BeforeWrite = delegate(string op, Type t)
                {
                    seen++;
                    if (seen == failAt) throw new DatastoreException("simulated failure on write " + failAt + " (" + op + " " + t.Name + ")");
                };
                T.Expect<DatastoreException>("bind fails part-way", "simulated failure", () => fx.App.Policies.Bind(fx.Agent, b, 4));
                fx.Store.BeforeWrite = null;
                T.Equal("no table gained or lost rows", string.Empty, Changed(before, DemoGuard.RowCounts(fx.Store)));
                Policy policyAfter = fx.Store.Get<Policy>(b);
                T.Equal("policy still a quote", Status.Quoted, policyAfter.Status);
                T.Check("policy row version unchanged", object.Equals(policyBefore.Version, policyAfter.Version));
                T.Check("no bound date", !policyAfter.BoundOn.HasValue);

                fx.App.Policies.Bind(fx.Agent, b, 4);
                T.Equal("retry binds the policy", Status.InForce, fx.Store.Get<Policy>(b).Status);
                T.Equal("retry creates the schedule", 5, Rows<Invoice>(fx, "PolicyId", b));
                T.Equal("invoice numbers stay unique and consecutive", fx.Store.Count<Invoice>(new Query()), fx.Store.Count<Invoice>(new Query().Ne("InvoiceNo", string.Empty)));
            }

            using (Fx fx = new Fx())
            {
                // Issuing a payment updates the payment, the claim, the activity trail and the ceded loss together.
                fx.AddTreaty("TR-RB", 0.40m, 100000m, 500000m);
                int claim = fx.MakeClaim();
                int pay = fx.App.Claims.RequestPayment(fx.Adj, claim, "Synthetic Payee", "Indemnity", 1000m);
                fx.App.Claims.ApprovePayment(fx.Adj2, pay);
                Dictionary<string, int> before = DemoGuard.RowCounts(fx.Store);
                Claim claimBefore = fx.Store.Get<Claim>(claim);
                fx.Store.BeforeWrite = delegate(string op, Type t)
                {
                    if (op == "Insert" && t == typeof(Cession)) throw new DatastoreException("simulated cession failure");
                };
                T.Expect<DatastoreException>("issue fails while ceding the loss", "simulated cession failure", () => fx.App.Claims.IssuePayment(fx.Adj, pay));
                fx.Store.BeforeWrite = null;
                T.Equal("no table changed", string.Empty, Changed(before, DemoGuard.RowCounts(fx.Store)));
                ClaimPayment p = fx.Store.Get<ClaimPayment>(pay);
                T.Equal("payment still approved", Status.Approved, p.Status);
                T.Check("no issue date", !p.IssuedOn.HasValue);
                Claim claimAfter = fx.Store.Get<Claim>(claim);
                T.Equal("claim paid total unchanged", 0m, claimAfter.TotalPaid);
                T.Check("claim version unchanged", object.Equals(claimBefore.Version, claimAfter.Version));

                fx.App.Claims.IssuePayment(fx.Adj, pay);
                T.Equal("retry issues the payment", Status.Issued, fx.Store.Get<ClaimPayment>(pay).Status);
                T.Equal("retry updates the claim", 1000m, fx.Store.Get<Claim>(claim).TotalPaid);
                T.Equal("retry cedes the loss", 400m, fx.Store.Sum<Cession>("Amount", new Query().Eq("ClaimId", claim)));
            }

            using (Fx fx = new Fx())
            {
                // The same failure inside a batch run: the item fails alone, nothing is half-written, and the next run completes it.
                fx.AddTreaty("TR-RB", 0.40m, 100000m, 500000m);
                int claim = fx.MakeClaim();
                int pay = fx.App.Claims.RequestPayment(fx.Adj, claim, "Synthetic Payee", "Indemnity", 800m);
                fx.App.Claims.ApprovePayment(fx.Adj2, pay);
                fx.Store.BeforeWrite = delegate(string op, Type t)
                {
                    if (op == "Insert" && t == typeof(Cession)) throw new DatastoreException("simulated cession failure");
                };
                JobResult r = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                fx.Store.BeforeWrite = null;
                T.Equal("run finished with errors", BatchRunner.WithErrors, r.Status);
                T.Equal("one failed item", 1, r.Failed);
                T.Equal("payment untouched", Status.Approved, fx.Store.Get<ClaimPayment>(pay).Status);
                T.Equal("claim untouched", 0m, fx.Store.Get<Claim>(claim).TotalPaid);
                T.Equal("no loss cession written", 0, Rows<Cession>(fx, "ClaimId", claim));
                JobResult next = fx.App.Batch.Run(fx.Oper, "Payment", fx.Today);
                T.Equal("next run succeeds", Status.Succeeded, next.Status);
                T.Equal("payment issued by the next run", Status.Issued, fx.Store.Get<ClaimPayment>(pay).Status);
                T.Equal("claim paid", 800m, fx.Store.Get<Claim>(claim).TotalPaid);
                T.Equal("loss ceded once", 1, Rows<Cession>(fx, "ClaimId", claim));
            }

            using (Fx fx = new Fx())
            {
                // A failure while recording a payment against an invoice leaves the invoice and ledger as they were.
                int policy = fx.BoundPolicy(1, 0);
                Invoice inv = fx.FirstInvoice(policy);
                Dictionary<string, int> before = DemoGuard.RowCounts(fx.Store);
                fx.Store.BeforeWrite = delegate(string op, Type t)
                {
                    if (op == "Update" && t == typeof(Invoice)) throw new DatastoreException("simulated invoice failure");
                };
                T.Expect<DatastoreException>("payment fails while updating the invoice", "simulated invoice failure", () => fx.App.Billing.RecordPayment(fx.Bill, inv.Id, 100m, "Check", "REF-RB"));
                fx.Store.BeforeWrite = null;
                T.Equal("no payment row left behind", string.Empty, Changed(before, DemoGuard.RowCounts(fx.Store)));
                T.Equal("invoice unpaid", 0m, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
                fx.App.Billing.RecordPayment(fx.Bill, inv.Id, 100m, "Check", "REF-RB");
                T.Equal("retry posts the payment", 100m, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
            }
        }

        public static void Concurrency()
        {
            using (Fx fx = new Fx())
            {
                // Two screens open on the same customer: the second save is rejected, not silently overwriting the first.
                int cust = fx.MakeCustomer();
                Customer first = fx.Store.Get<Customer>(cust);
                Customer second = fx.Store.Get<Customer>(cust);
                first.Phone = "555-0111";
                fx.Store.Update(first);
                second.Phone = "555-0222";
                T.Expect<ConcurrencyException>("stale customer update is rejected", "changed by another user", () => fx.Store.Update(second));
                Customer now = fx.Store.Get<Customer>(cust);
                T.Equal("first writer's value kept", "555-0111", now.Phone);
                T.Check("row version advanced", !object.Equals(now.Version, second.Version));
                second = fx.Store.Get<Customer>(cust);
                second.Phone = "555-0222";
                fx.Store.Update(second);
                T.Equal("a reloaded copy can be saved", "555-0222", fx.Store.Get<Customer>(cust).Phone);
            }

            using (Fx fx = new Fx())
            {
                // A stale claim copy cannot overwrite a reserve change made through the service in the meantime.
                int claim = fx.MakeClaim();
                Claim stale = fx.Store.Get<Claim>(claim);
                fx.App.Claims.ChangeReserve(fx.Adj, claim, "Indemnity", 100m, "Concurrent edit");
                stale.Status = Status.Closed;
                T.Expect<ConcurrencyException>("stale claim update is rejected", () => fx.Store.Update(stale));
                Claim now = fx.Store.Get<Claim>(claim);
                T.Equal("reserve change kept", 2600m, now.TotalReserve);
                T.Equal("status not overwritten", Status.Open, now.Status);

                // Same for an invoice: a stale copy cannot erase a posted payment.
                int policy = fx.BoundPolicy(1, 0);
                Invoice inv = fx.FirstInvoice(policy);
                Invoice staleInvoice = fx.Store.Get<Invoice>(inv.Id);
                fx.App.Billing.RecordPayment(fx.Bill, inv.Id, 100m, "Check", "REF-C1");
                staleInvoice.PaidAmount = 0m;
                T.Expect<ConcurrencyException>("stale invoice update is rejected", () => fx.Store.Update(staleInvoice));
                T.Equal("posted payment kept", 100m, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
            }

            using (Fx fx = new Fx())
            {
                // Double submits: the second click on an approval, issue, payment or reversal is refused and changes nothing.
                int claim = fx.MakeClaim();
                int pay = fx.App.Claims.RequestPayment(fx.Adj, claim, "Synthetic Payee", "Indemnity", 100m);
                fx.App.Claims.ApprovePayment(fx.Adj2, pay);
                T.Expect<BusinessRuleException>("second approval", "already Approved", () => fx.App.Claims.ApprovePayment(fx.Adj2, pay));
                fx.App.Claims.IssuePayment(fx.Adj, pay);
                T.Expect<BusinessRuleException>("second issue", "Only an approved payment", () => fx.App.Claims.IssuePayment(fx.Adj, pay));
                T.Equal("paid once", 100m, fx.Store.Get<Claim>(claim).TotalPaid);

                int policy = fx.BoundPolicy(1, 0);
                Invoice inv = fx.FirstInvoice(policy);
                int p1 = fx.App.Billing.RecordPayment(fx.Bill, inv.Id, inv.Amount, "Check", "REF-D1");
                T.Expect<BusinessRuleException>("paying a paid invoice", "already paid", () => fx.App.Billing.RecordPayment(fx.Bill, inv.Id, inv.Amount, "Check", "REF-D2"));
                T.Equal("invoice paid once", inv.Amount, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
                fx.App.Billing.ReversePayment(fx.Bill, p1, "Returned item");
                T.Expect<BusinessRuleException>("second reversal", "already Reversed", () => fx.App.Billing.ReversePayment(fx.Bill, p1, "Returned item"));
                T.Equal("invoice reopened once", 0m, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
            }
        }
    }
}
