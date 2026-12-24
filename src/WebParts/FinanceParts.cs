// Underwriting, billing and reinsurance web parts.
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class ReferralQueuePart : PiPart
    {
        private List<Referral> queue;

        protected override string AreaKey { get { return "underwriting"; } }
        protected override string Heading { get { return "Referral queue"; } }

        protected override void Act(string action)
        {
            if (action != "approve" && action != "decline") return;
            App.Underwriting.Decide(User, ArgInt("Referral"), action == "approve", Value("note" + ActionArg));
            Ok(action == "approve" ? "Referral approved. The policy is back to Quoted." : "Referral declined.");
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Underwriter))
            {
                sb.Append("<p>The referral queue is visible to underwriters.</p>");
                return;
            }
            queue = App.Underwriting.Queue(User);
            HtmlTable t = new HtmlTable("No referrals are waiting.", "Created", "Policy id", "Reason", "Requested by", "Decision");
            foreach (Referral r in queue)
            {
                string form = "<input type=\"text\" name=\"" + Html.Enc(Field("note" + r.Id)) + "\" size=\"20\" maxlength=\"200\" aria-label=\"Decision note\" /> "
                    + Button("approve", "Approve", r.Id) + " " + Button("decline", "Decline", r.Id);
                t.Add(r.CreatedOn, Html.Link(r.PolicyId.ToString(), AreaUrl("policies", "id", r.PolicyId.ToString())), r.Reason, r.RequestedBy, new SafeHtml(form));
            }
            sb.Append(t.ToString());
        }
    }

    public sealed class RatingTablesPart : PiPart
    {
        protected override string AreaKey { get { return "underwriting"; } }
        protected override string Heading { get { return "Rating factors and moratoriums"; } }

        protected override void Act(string action)
        {
            if (action == "factor")
            {
                RatingFactor f = new RatingFactor();
                f.Category = Value("fcat");
                f.FactorKey = Value("fkey");
                f.Factor = Input.Decimal(Value("fval"), "Factor");
                f.Active = Checked("factive");
                App.Underwriting.SaveRatingFactor(User, f);
                Ok("Rating factor saved.");
            }
            else if (action == "moratorium")
            {
                Moratorium m = new Moratorium();
                m.Name = Value("mname");
                m.State = Value("mstate").ToUpperInvariant();
                m.PostalPrefix = Value("mprefix");
                m.StartDate = Input.Date(Value("mstart"), "Start date");
                m.EndDate = Input.Date(Value("mend"), "End date");
                m.Reason = Value("mreason");
                m.Active = true;
                App.Underwriting.AddMoratorium(User, m);
                Ok("Moratorium added. New quotes in the area are refused.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            sb.Append(Html.Heading("Rating factors"));
            HtmlTable f = new HtmlTable("No rating factors.", "Category", "Key", "Factor", "Active");
            foreach (RatingFactor r in App.Underwriting.RatingFactors(User)) f.Add(r.Category, r.FactorKey, r.Factor.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), r.Active);
            sb.Append(f.ToString());
            sb.Append(Html.Heading("Moratoriums"));
            HtmlTable m = new HtmlTable("No moratoriums.", "Name", "State", "Postal prefix", "From", "To", "Active", "Reason");
            foreach (Moratorium x in App.Underwriting.Moratoriums(User)) m.Add(x.Name, x.State, x.PostalPrefix, x.StartDate, x.EndDate, x.Active, x.Reason);
            sb.Append(m.ToString());
            if (!Can(Roles.Admin)) return;
            sb.Append(FieldSet("Save rating factor", TextBox("Category", "fcat", V("fcat", ""), 16) + TextBox("Key", "fkey", V("fkey", ""), 16)
                + TextBox("Factor (for example 1.1500)", "fval", V("fval", ""), 8) + Check("Active", "factive", true) + Button("factor", "Save factor")));
            sb.Append(FieldSet("Add moratorium", TextBox("Name", "mname", V("mname", ""), 60) + TextBox("State (2 letters)", "mstate", V("mstate", ""), 2)
                + TextBox("Postal prefix (optional)", "mprefix", V("mprefix", ""), 5) + TextBox("Start (yyyy-mm-dd)", "mstart", V("mstart", ""), 10)
                + TextBox("End (yyyy-mm-dd)", "mend", V("mend", ""), 10) + TextBox("Reason", "mreason", V("mreason", ""), 200) + Button("moratorium", "Add moratorium")));
        }
    }

    public sealed class WorksheetPart : PiPart
    {
        private RatingResult result;

        protected override string AreaKey { get { return "underwriting"; } }
        protected override string Heading { get { return "Quote worksheet"; } }

        protected override void Act(string action)
        {
            if (action != "rate") return;
            List<Property> found = new List<Property>();
            Customer c = App.Customers.Search(User, string.Empty, string.Empty, Value("wcust"), 1).Count > 0 ? App.Customers.Search(User, string.Empty, string.Empty, Value("wcust"), 1)[0] : null;
            if (c == null) throw new ValidationException(new string[] { "Customer number " + Value("wcust") + " was not found." });
            foreach (Property p in App.Customers.Detail(User, c.Id).Properties) if (p.PropertyNo == Value("wprop")) found.Add(p);
            if (found.Count == 0) throw new ValidationException(new string[] { "Property " + Value("wprop") + " was not found for that customer." });
            result = App.Underwriting.Worksheet(User, found[0].Id, Input.Decimal(Value("wded"), "Deductible"));
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Agent, Roles.Underwriter, Roles.Auditor))
            {
                sb.Append("<p>Worksheets are available to agents, underwriters and auditors.</p>");
                return;
            }
            sb.Append(FieldSet("Rate a property", TextBox("Customer no.", "wcust", V("wcust", ""), 20) + TextBox("Property no.", "wprop", V("wprop", ""), 20)
                + Choice("Deductible", "wded", PolicyUi.Deductibles(), V("wded", "1000.00"), false) + Button("rate", "Show worksheet")));
            if (result != null) sb.Append(PolicyQuotePart.DrawWorksheet(result));
        }
    }

    public sealed class InvoicePart : PiPart
    {
        protected override string AreaKey { get { return "billing"; } }
        protected override string Heading { get { return "Invoices and payments"; } }

        private List<Invoice> results;

        protected override void HandleGet()
        {
            DateTime? before = Input.OptionalDate(Param("before"), "Due before");
            if (Param("q") == "1") results = App.Billing.SearchInvoices(User, Param("status"), ParamInt("policy"), before, 50);
        }

        protected override void Act(string action)
        {
            if (action == "search")
            {
                Input.OptionalDate(Value("sbefore"), "Due before");
                Redirect(Url("q", "1", "status", Value("sstatus"), "before", Value("sbefore")));
            }
            else if (action == "pay")
            {
                int id = PageInvoice();
                App.Billing.RecordPayment(User, id, Input.Decimal(Value("amount"), "Amount"), Value("method"), Value("ref"));
                Ok("Payment posted.");
            }
            else if (action == "reverse")
            {
                App.Billing.ReversePayment(User, ArgInt("Payment"), Value("rev" + ActionArg));
                Ok("Payment reversed. The invoice is open again.");
            }
        }

        private int PageInvoice()
        {
            int id = ParamInt("inv");
            if (id == 0) throw new ValidationException(new string[] { "Choose an invoice first." });
            return id;
        }

        protected override void Draw(StringBuilder sb)
        {
            int inv = ParamInt("inv");
            if (inv > 0) DrawInvoice(sb, inv);
            sb.Append(TextBox("Status (Open, PartPaid, Paid, Overdue, Void)", "sstatus", Param("status"), 14));
            sb.Append(TextBox("Due before (yyyy-mm-dd)", "sbefore", Param("before"), 10));
            sb.Append(Button("search", "Search invoices"));
            if (Param("q") != "1") return;
            HtmlTable t = new HtmlTable("No invoices match.", "Invoice", "Policy id", "Kind", "Due", "Amount", "Paid", "Status");
            if (results != null)
            {
                foreach (Invoice i in results) t.Add(Link(i.InvoiceNo, "inv", i.Id.ToString()), i.PolicyId, i.Kind, i.DueDate, i.Amount, i.PaidAmount, i.Status);
            }
            sb.Append(t.ToString());
            if (results != null && results.Count == 50) sb.Append("<p class=\"pi-note\">Showing the first 50 matches. Narrow the search.</p>");
        }

        private void DrawInvoice(StringBuilder sb, int id)
        {
            Invoice i = App.Store.Require<Invoice>(id);
            sb.Append(Html.Pairs("Invoice", i.InvoiceNo, "Status", i.Status, "Due", Text.Fmt(i.DueDate), "Amount", Money.Format(i.Amount), "Paid", Money.Format(i.PaidAmount), "Open balance", Money.Format(i.Amount - i.PaidAmount)));
            if (Can(Roles.Billing) && i.Status != Status.Void && i.Amount > i.PaidAmount)
            {
                sb.Append(FieldSet("Post payment", TextBox("Amount", "amount", V("amount", Text.Fmt(i.Amount - i.PaidAmount)), 14)
                    + Choice("Method", "method", new string[] { "Check", "ACH", "Card", "Cash" }, V("method", "Check"), false) + TextBox("Reference", "ref", V("ref", ""), 40) + Button("pay", "Post payment")));
            }
            if (!Can(Roles.Billing, Roles.Auditor)) return;
            HtmlTable t = new HtmlTable("No payments yet.", "Id", "Received", "Amount", "Method", "Reference", "By", "Status", "Reverse");
            foreach (BillingPayment p in App.Billing.Payments(User, id))
            {
                string form = p.Status == Status.Posted && Can(Roles.Billing)
                    ? "<input type=\"text\" name=\"" + Html.Enc(Field("rev" + p.Id)) + "\" size=\"16\" maxlength=\"200\" aria-label=\"Reversal reason\" /> " + Button("reverse", "Reverse", p.Id)
                    : string.Empty;
                t.Add(p.Id, p.ReceivedOn, p.Amount, p.Method, p.Reference, p.ReceivedBy, p.Status, new SafeHtml(form));
            }
            sb.Append(t.ToString());
        }
    }

    public sealed class RefundPart : PiPart
    {
        protected override string AreaKey { get { return "billing"; } }
        protected override string Heading { get { return "Refunds"; } }

        protected override void Act(string action)
        {
            if (action == "request")
            {
                string policyNo = Value("rpolicy");
                Policy match = null;
                foreach (Policy p in App.Policies.Search(User, policyNo, string.Empty, 0, null, 5)) if (p.PolicyNo == policyNo) match = p;
                if (match == null) throw new ValidationException(new string[] { "Policy number " + policyNo + " was not found." });
                App.Billing.RequestRefund(User, match.Id, Input.Decimal(Value("ramount"), "Amount"), Value("rreason"));
                Ok("Refund requested.");
            }
            else if (action == "approve") { App.Billing.ApproveRefund(User, ArgInt("Refund")); Ok("Refund approved."); }
            else if (action == "issue") { App.Billing.IssueRefund(User, ArgInt("Refund")); Ok("Refund issued."); }
            else if (action == "reject") { App.Billing.RejectRefund(User, ArgInt("Refund"), Value("rj" + ActionArg)); Ok("Refund rejected."); }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Billing, Roles.Auditor))
            {
                sb.Append("<p>Refunds are visible to billing clerks and auditors.</p>");
                return;
            }
            if (Can(Roles.Billing))
            {
                sb.Append(FieldSet("Request refund", TextBox("Policy number", "rpolicy", V("rpolicy", ""), 24) + TextBox("Amount", "ramount", V("ramount", ""), 14)
                    + TextBox("Reason", "rreason", V("rreason", ""), 200) + Button("request", "Request refund")));
            }
            HtmlTable t = new HtmlTable("No refunds.", "Id", "Policy id", "Amount", "Reason", "Status", "Requested by", "Approved by", "Action");
            foreach (Refund r in App.Billing.Refunds(User, Param("status")))
            {
                StringBuilder a = new StringBuilder();
                if (Can(Roles.Billing))
                {
                    if (r.Status == Status.Requested) a.Append(Button("approve", "Approve", r.Id));
                    if (r.Status == Status.Approved) a.Append(Button("issue", "Issue", r.Id));
                    if (r.Status == Status.Requested || r.Status == Status.Approved)
                    {
                        a.Append(" <input type=\"text\" name=\"").Append(Html.Enc(Field("rj" + r.Id))).Append("\" size=\"14\" maxlength=\"200\" aria-label=\"Reject reason\" /> ").Append(Button("reject", "Reject", r.Id));
                    }
                }
                t.Add(r.Id, Html.Link(r.PolicyId.ToString(), AreaUrl("policies", "id", r.PolicyId.ToString())), r.Amount, r.Reason, r.Status, r.RequestedBy, r.ApprovedBy, new SafeHtml(a.ToString()));
            }
            sb.Append(t.ToString());
        }
    }

    public sealed class CommissionAgingPart : PiPart
    {
        protected override string AreaKey { get { return "billing"; } }
        protected override string Heading { get { return "Commissions and aging"; } }

        protected override void Act(string action)
        {
            if (action == "paycomm")
            {
                decimal net = App.Billing.PayCommissions(User, Value("agent").ToUpperInvariant());
                Ok("Commission paid: " + Money.Format(net) + ".");
            }
            else if (action == "overdue")
            {
                int n = App.Billing.MarkOverdue(User, App.Clock.Today);
                Ok(n + " invoice(s) marked overdue.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Billing, Roles.Auditor))
            {
                sb.Append("<p>Commissions and aging are visible to billing clerks and auditors.</p>");
                return;
            }
            sb.Append(Html.Heading("Aging as of " + Text.Fmt(App.Clock.Today)));
            HtmlTable ag = new HtmlTable("No open invoices.", "Bucket", "Open amount", "Invoices");
            foreach (AgingLine l in App.Billing.Aging(User, App.Clock.Today)) ag.Add(l.Bucket, l.Amount, l.Invoices);
            sb.Append(ag.ToString());
            if (Can(Roles.Billing))
            {
                sb.Append(FieldSet("Mark overdue invoices", "<p>Applies the grace period to open invoices past due.</p>" + Button("overdue", "Mark overdue")));
                sb.Append(FieldSet("Pay accrued commission", TextBox("Agent code", "agent", V("agent", ""), 10) + Button("paycomm", "Pay commission")));
            }
            sb.Append(Html.Heading("Commissions"));
            HtmlTable c = new HtmlTable("No commissions.", "Created", "Policy id", "Agent", "Rate", "Amount", "Status");
            foreach (Commission x in App.Billing.Commissions(User, Param("agent"), Param("cstatus")))
            {
                c.Add(x.CreatedOn, x.PolicyId, x.AgentCode, x.Rate.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), x.Amount, x.Status);
            }
            sb.Append(c.ToString());
        }
    }

    public sealed class TreatyPart : PiPart
    {
        protected override string AreaKey { get { return "reinsurance"; } }
        protected override string Heading { get { return "Treaties and position"; } }

        protected override void Act(string action)
        {
            if (action != "save") return;
            Treaty t = new Treaty();
            t.TreatyNo = Value("tno");
            t.Name = Value("tname");
            t.Reinsurer = Value("treinsurer");
            t.CededShare = Input.Decimal(Value("tshare"), "Ceded share");
            t.RetentionLimit = Input.Decimal(Value("tret"), "Retention limit");
            t.TreatyLimit = Input.Decimal(Value("tlimit"), "Treaty limit");
            t.EffectiveFrom = Input.Date(Value("tfrom"), "Effective from");
            t.EffectiveTo = Input.Date(Value("tto"), "Effective to");
            t.Active = Checked("tactive");
            App.Reinsurance.SaveTreaty(User, t);
            Ok("Treaty saved.");
        }

        protected override void Draw(StringBuilder sb)
        {
            HtmlTable t = new HtmlTable("No treaties.", "Treaty", "Name", "Reinsurer", "Ceded share", "Retention", "Limit", "From", "To", "Active");
            foreach (Treaty x in App.Reinsurance.Treaties(User))
            {
                t.Add(x.TreatyNo, x.Name, x.Reinsurer, x.CededShare.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), x.RetentionLimit, x.TreatyLimit, x.EffectiveFrom, x.EffectiveTo, x.Active);
            }
            sb.Append(t.ToString());
            sb.Append(Html.Heading("Position"));
            HtmlTable p = new HtmlTable("No cessions yet.", "Treaty", "Name", "Ceded premium", "Ceded loss", "Remaining limit");
            foreach (string[] row in App.Reinsurance.TreatyPosition(User)) p.Add((object[])row);
            sb.Append(p.ToString());
            if (!Can(Roles.Reinsurance)) return;
            sb.Append(FieldSet("Save treaty (an existing number is updated)", TextBox("Treaty no.", "tno", V("tno", ""), 20) + TextBox("Name", "tname", V("tname", ""), 80)
                + TextBox("Reinsurer", "treinsurer", V("treinsurer", ""), 80) + TextBox("Ceded share (0.0000 to 0.9000)", "tshare", V("tshare", ""), 6)
                + TextBox("Retention limit", "tret", V("tret", ""), 14) + TextBox("Treaty limit", "tlimit", V("tlimit", ""), 14)
                + TextBox("Effective from (yyyy-mm-dd)", "tfrom", V("tfrom", ""), 10) + TextBox("Effective to (yyyy-mm-dd)", "tto", V("tto", ""), 10)
                + Check("Active", "tactive", true) + Button("save", "Save treaty")));
        }
    }
}
