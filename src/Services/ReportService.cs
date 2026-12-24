// Filtered reports with a generated-at stamp, empty-state flag and CSV export. Every report goes through
// the same ReportTable shape so the web part renders and exports them identically.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class ReportTable
    {
        public string Title;
        public DateTime GeneratedAt;
        public string Filter;
        public readonly List<string> Header = new List<string>();
        public readonly List<IList<string>> Rows = new List<IList<string>>();
        public bool Truncated;

        public bool IsEmpty { get { return Rows.Count == 0; } }

        public string ToCsv()
        {
            return Csv.Build(Header, Rows);
        }

        public void Add(params string[] cells)
        {
            Rows.Add(new List<string>(cells));
        }
    }

    public sealed class ReportService : ServiceBase
    {
        public ReportService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        private ReportTable Start(string title, string filter, params string[] header)
        {
            ReportTable t = new ReportTable();
            t.Title = title;
            t.Filter = filter;
            t.GeneratedAt = Clock.Now;
            t.Header.AddRange(header);
            return t;
        }

        private int RowLimit() { return Config.Int("ReportRowLimit"); }

        public ReportTable Policies(Principal caller, string status, DateTime? effectiveFrom, DateTime? effectiveTo)
        {
            Authorization.RequireAny(caller, Roles.Underwriter, Roles.Agent, Roles.Billing, Roles.Reinsurance, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (effectiveFrom.HasValue) q.Ge("EffectiveDate", effectiveFrom.Value);
            if (effectiveTo.HasValue) q.Le("EffectiveDate", effectiveTo.Value);
            q.Asc("PolicyNo").Take(RowLimit() + 1);
            ReportTable t = Start("Policy report", "Status=" + (status ?? "any") + " From=" + Text.Fmt(effectiveFrom) + " To=" + Text.Fmt(effectiveTo),
                "PolicyNo", "Customer", "Product", "Status", "Effective", "Expires", "AnnualPremium", "Agent");
            foreach (Policy p in Store.Find<Policy>(q))
            {
                if (t.Rows.Count >= RowLimit()) { t.Truncated = true; break; }
                Customer c = Store.Require<Customer>(p.CustomerId);
                t.Add(p.PolicyNo, c.FullName, p.Product, p.Status, Text.Fmt(p.EffectiveDate), Text.Fmt(p.ExpirationDate), Text.Fmt(p.AnnualPremium), p.AgentCode);
            }
            Audit.Record(caller.LoginName, "Report", "Report", 0, "OK", "Policies " + t.Rows.Count + " rows");
            return t;
        }

        public ReportTable Claims(Principal caller, string status, string lossType, DateTime? lossFrom, DateTime? lossTo)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager, Roles.Underwriter, Roles.Reinsurance, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (!Text.IsBlank(lossType)) q.Eq("LossType", lossType);
            if (lossFrom.HasValue) q.Ge("LossDate", lossFrom.Value);
            if (lossTo.HasValue) q.Le("LossDate", lossTo.Value);
            q.Asc("ClaimNo").Take(RowLimit() + 1);
            ReportTable t = Start("Claims report", "Status=" + (status ?? "any") + " Loss=" + (lossType ?? "any"),
                "ClaimNo", "Policy", "LossDate", "LossType", "Status", "Reserve", "Paid", "Recovered", "Fraud", "AssignedTo", "Description");
            foreach (Claim c in Store.Find<Claim>(q))
            {
                if (t.Rows.Count >= RowLimit()) { t.Truncated = true; break; }
                Policy p = Store.Require<Policy>(c.PolicyId);
                t.Add(c.ClaimNo, p.PolicyNo, Text.Fmt(c.LossDate), c.LossType, c.Status, Text.Fmt(c.TotalReserve), Text.Fmt(c.TotalPaid),
                    Text.Fmt(c.TotalRecovered), c.FraudStatus, c.AssignedTo ?? string.Empty, c.Description);
            }
            Audit.Record(caller.LoginName, "Report", "Report", 0, "OK", "Claims " + t.Rows.Count + " rows");
            return t;
        }

        public ReportTable Billing(Principal caller, string status, DateTime? dueBefore)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (dueBefore.HasValue) q.Lt("DueDate", dueBefore.Value);
            q.Asc("DueDate").Take(RowLimit() + 1);
            ReportTable t = Start("Billing report", "Status=" + (status ?? "any") + " DueBefore=" + Text.Fmt(dueBefore),
                "InvoiceNo", "PolicyId", "Kind", "Amount", "Paid", "Balance", "Due", "Status");
            foreach (Invoice i in Store.Find<Invoice>(q))
            {
                if (t.Rows.Count >= RowLimit()) { t.Truncated = true; break; }
                t.Add(i.InvoiceNo, i.PolicyId.ToString(), i.Kind, Text.Fmt(i.Amount), Text.Fmt(i.PaidAmount), Text.Fmt(i.Amount - i.PaidAmount), Text.Fmt(i.DueDate), i.Status);
            }
            Audit.Record(caller.LoginName, "Report", "Report", 0, "OK", "Billing " + t.Rows.Count + " rows");
            return t;
        }

        /// <summary>Operational report: job runs, newest first.</summary>
        public ReportTable Jobs(Principal caller, string jobName)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(jobName)) q.Eq("JobName", jobName);
            q.Desc("StartedOn").Take(RowLimit());
            ReportTable t = Start("Batch job report", "Job=" + (jobName ?? "any"), "Id", "Job", "Started", "Finished", "Status", "Processed", "Failed", "Message");
            foreach (JobRun r in Store.Find<JobRun>(q))
            {
                t.Add(r.Id.ToString(), r.JobName, r.StartedOn.ToString("yyyy-MM-dd HH:mm:ss"),
                    r.FinishedOn.HasValue ? r.FinishedOn.Value.ToString("yyyy-MM-dd HH:mm:ss") : string.Empty,
                    r.Status, r.Processed.ToString(), r.Failed.ToString(), r.Message ?? string.Empty);
            }
            return t;
        }

        public ReportTable Aging(Principal caller, DateTime asOf)
        {
            List<AgingLine> lines = new BillingService(Store, Clock, Audit).Aging(caller, asOf);
            ReportTable t = Start("Receivables aging", "AsOf=" + Text.Fmt(asOf), "Bucket", "Invoices", "OpenAmount");
            foreach (AgingLine l in lines) t.Add(l.Bucket, l.Invoices.ToString(), Text.Fmt(l.Amount));
            return t;
        }
    }

    /// <summary>Counts and totals for the dashboard web part.</summary>
    public sealed class DashboardData
    {
        public int Customers, Policies, InForce, OpenClaims, PendingReferrals, OverdueInvoices, FraudReviews, OpenTasks;
        public decimal PremiumInForce, ReservesOpen, PaidToDate, Receivable;
        public DateTime GeneratedAt;
    }

    public sealed class DashboardService : ServiceBase
    {
        public DashboardService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public DashboardData Load(Principal caller)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            DashboardData d = new DashboardData();
            d.GeneratedAt = Clock.Now;
            d.Customers = Store.Count<Customer>(new Query());
            d.Policies = Store.Count<Policy>(new Query());
            d.InForce = Store.Count<Policy>(new Query().Eq("Status", Status.InForce));
            d.PremiumInForce = Store.Sum<Policy>("AnnualPremium", new Query().Eq("Status", Status.InForce));
            Query openClaims = new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened });
            d.OpenClaims = Store.Count<Claim>(openClaims);
            d.ReservesOpen = Store.Sum<Claim>("TotalReserve", new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened }))
                - Store.Sum<Claim>("TotalPaid", new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened }));
            d.PaidToDate = Store.Sum<Claim>("TotalPaid", new Query());
            d.PendingReferrals = Store.Count<Referral>(new Query().Eq("Status", Status.Pending));
            d.OverdueInvoices = Store.Count<Invoice>(new Query().Eq("Status", Status.Overdue));
            d.Receivable = Store.Sum<Invoice>("Amount", new Query().Ne("Status", Status.Void)) - Store.Sum<Invoice>("PaidAmount", new Query().Ne("Status", Status.Void));
            d.FraudReviews = Store.Count<Claim>(new Query().Eq("FraudStatus", FraudState.Review));
            d.OpenTasks = Store.Count<TaskItem>(new Query().Eq("AssignedTo", caller.LoginName).Ne("Status", Status.Done));
            return d;
        }
    }
}
