// Policy web parts: search, quote with rating worksheet, and the policy detail page with bind, endorse, cancel, reinstate and renew.
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    internal static class PolicyUi
    {
        public static readonly string[] Statuses = { Status.Quoted, Status.Referred, Status.Declined, Status.InForce, Status.Cancelled, Status.Expired };
        public static readonly string[] Installments = { "1", "2", "4", "12" };

        public static List<string> Deductibles()
        {
            List<string> l = new List<string>();
            foreach (decimal d in PolicyRules.Deductibles) l.Add(Text.Fmt(d));
            return l;
        }
    }

    public sealed class PolicySearchPart : PiPart
    {
        private List<Policy> results;

        protected override string AreaKey { get { return "policies"; } }
        protected override string Heading { get { return "Policies"; } }

        protected override void HandleGet()
        {
            if (Param("q") != "1") return;
            DateTime? before = Input.OptionalDate(Param("before"), "Expires before");
            results = App.Policies.Search(User, Param("no"), Param("status"), 0, before, 50);
        }

        protected override void Act(string action)
        {
            if (action != "search") return;
            Input.OptionalDate(Value("sbefore"), "Expires before");
            Redirect(Url("q", "1", "no", Value("sno"), "status", Value("sstatus"), "before", Value("sbefore")));
        }

        protected override void Draw(StringBuilder sb)
        {
            sb.Append(TextBox("Policy no. contains", "sno", Param("no"), 24));
            sb.Append(Choice("Status", "sstatus", PolicyUi.Statuses, Param("status"), true));
            sb.Append(TextBox("Expires before (yyyy-mm-dd)", "sbefore", Param("before"), 10));
            sb.Append(Button("search", "Search"));
            if (Param("q") != "1") return;
            HtmlTable t = new HtmlTable("No policies match.", "Policy", "Product", "Status", "Effective", "Expires", "Annual premium", "Agent");
            if (results != null)
            {
                foreach (Policy p in results)
                {
                    t.Add(Link(p.PolicyNo, "id", p.Id.ToString()), p.Product, p.Status, p.EffectiveDate, p.ExpirationDate, p.AnnualPremium, p.AgentCode);
                }
            }
            sb.Append(t.ToString());
            if (results != null && results.Count == 50) sb.Append("<p class=\"pi-note\">Showing the first 50 matches. Narrow the search.</p>");
        }
    }

    /// <summary>Quote form. Reached from a customer page (?area=policies&amp;cid=...). Rates first, then stores the quote.</summary>
    public sealed class PolicyQuotePart : PiPart
    {
        private RatingResult worksheet;
        private CustomerDetail customer;

        protected override string AreaKey { get { return "policies"; } }
        protected override string Heading { get { return "New quote"; } }

        private int CustomerId
        {
            get
            {
                return ParamInt("cid");
            }
        }

        private Property PropertyByNo(string propertyNo)
        {
            foreach (Property p in customer.Properties) if (p.PropertyNo == propertyNo) return p;
            throw new ValidationException(new string[] { "Choose one of the customer's properties." });
        }

        protected override void Act(string action)
        {
            int cid = CustomerId;
            customer = App.Customers.Detail(User, cid);
            Property property = PropertyByNo(Value("prop"));
            decimal deductible = Input.Decimal(Value("ded"), "Deductible");
            if (action == "rate")
            {
                worksheet = App.Underwriting.Worksheet(User, property.Id, deductible);
                return;
            }
            if (action != "quote") return;
            QuoteRequest req = new QuoteRequest();
            req.CustomerId = cid;
            req.PropertyId = property.Id;
            req.Product = Value("product");
            req.Deductible = deductible;
            req.EffectiveDate = Input.Date(Value("eff"), "Effective date");
            req.AgentCode = Value("agent").ToUpperInvariant();
            int id = App.Policies.Quote(User, req);
            Redirect(AreaUrl("policies", "id", id.ToString()));
        }

        protected override void Draw(StringBuilder sb)
        {
            int cid = CustomerId;
            if (cid == 0)
            {
                sb.Append("<p class=\"pi-empty\">Open a customer and choose Quote a policy to start a quote.</p>");
                return;
            }
            if (!Can(Roles.Agent, Roles.Underwriter, Roles.Auditor))
            {
                sb.Append("<p>Your role cannot create quotes.</p>");
                return;
            }
            if (customer == null) customer = App.Customers.Detail(User, cid);
            sb.Append(Html.Pairs("Customer", customer.Customer.CustomerNo + " " + customer.Customer.FullName));
            if (customer.Properties.Count == 0)
            {
                sb.Append("<p class=\"pi-empty\">Add a property to the customer before quoting.</p>");
                return;
            }
            List<string> nos = new List<string>();
            foreach (Property p in customer.Properties) nos.Add(p.PropertyNo);
            string body = Choice("Property", "prop", nos, V("prop", nos[0]), false)
                + Choice("Product", "product", PolicyRules.Products, V("product", "HO3"), false)
                + Choice("Deductible", "ded", PolicyUi.Deductibles(), V("ded", "1000.00"), false)
                + TextBox("Effective date (yyyy-mm-dd)", "eff", V("eff", Text.Fmt(App.Clock.Today)), 10)
                + TextBox("Agent code (for example AG001)", "agent", V("agent", ""), 10)
                + Button("rate", "Show rating worksheet");
            if (Can(Roles.Agent, Roles.Underwriter)) body += Button("quote", "Create quote");
            sb.Append(FieldSet("Quote request", body));
            if (worksheet != null) sb.Append(DrawWorksheet(worksheet));
        }

        internal static string DrawWorksheet(RatingResult r)
        {
            StringBuilder sb = new StringBuilder(Html.Heading("Rating worksheet"));
            sb.Append(Html.Pairs("Dwelling premium", Money.Format(r.Dwelling), "Contents premium", Money.Format(r.Contents), "Liability premium", Money.Format(r.Liability),
                "Contents limit", Money.Format(r.ContentsLimit), "Liability limit", Money.Format(r.LiabilityLimit),
                "Annual premium", Money.Format(r.AnnualPremium), "Risk score", r.RiskScore.ToString(),
                "Referral required", r.ReferralRequired ? "Yes: " + r.ReferralReason : "No"));
            HtmlTable f = new HtmlTable("No rating factors applied.", "Factor applied");
            foreach (string s in r.Factors) f.Add(s);
            sb.Append(f.ToString());
            return sb.ToString();
        }
    }

    public sealed class PolicyDetailPart : PiPart
    {
        private PolicyDetail detail;

        protected override string AreaKey { get { return "policies"; } }
        protected override string Heading { get { return "Policy detail"; } }

        private int PolicyId
        {
            get
            {
                return ParamInt("id");
            }
        }

        protected override void Act(string action)
        {
            int id = PageId;
            if (action == "bind")
            {
                App.Policies.Bind(User, id, Input.Int(Value("inst"), "Installments"));
                Ok("Policy bound. Invoices, commission and reinsurance cession were created.");
            }
            else if (action == "endorse")
            {
                decimal change = App.Policies.Endorse(User, id, Input.Decimal(Value("rv"), "Replacement value"), Input.Decimal(Value("ded"), "Deductible"),
                    Input.Date(Value("eff"), "Effective date"), Value("ereason"));
                Ok("Endorsement recorded. Premium change " + Money.Format(change) + ".");
            }
            else if (action == "cancel")
            {
                decimal refund = App.Policies.Cancel(User, id, Input.Date(Value("cdate"), "Cancellation date"), Value("creason"));
                Ok("Policy cancelled. Return premium " + Money.Format(refund) + ".");
            }
            else if (action == "reinstate")
            {
                App.Policies.Reinstate(User, id, Value("ireason"));
                Ok("Policy reinstated.");
            }
            else if (action == "renew")
            {
                int newId = App.Policies.Renew(User, id);
                Redirect(AreaUrl("policies", "id", newId.ToString()));
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            int id = PolicyId;
            if (id == 0)
            {
                sb.Append("<p class=\"pi-empty\">Choose a policy from the search results.</p>");
                return;
            }
            detail = App.Policies.Detail(User, id);
            Policy p = detail.Policy;
            sb.Append(Html.Pairs("Policy", p.PolicyNo, "Status", p.Status, "Product", p.Product,
                "Customer", detail.Customer.CustomerNo + " " + detail.Customer.FullName,
                "Property", detail.Property.PropertyNo + " " + detail.Property.Street + ", " + detail.Property.City,
                "Term", Text.Fmt(p.EffectiveDate) + " to " + Text.Fmt(p.ExpirationDate),
                "Annual premium", Money.Format(p.AnnualPremium), "Deductible", Money.Format(p.Deductible),
                "Agent", p.AgentCode, "Balance due", Money.Format(detail.Balance)));
            sb.Append("<p>").Append(Html.Link("Customer page", AreaUrl("customers", "id", p.CustomerId.ToString())).Value).Append("</p>");
            DrawActions(sb, p);

            sb.Append(Html.Heading("Coverages"));
            HtmlTable cov = new HtmlTable("No coverages.", "Code", "Limit", "Premium");
            foreach (Coverage c in detail.Coverages) cov.Add(c.Code, c.LimitAmount, c.Premium);
            sb.Append(cov.ToString());

            sb.Append(Html.Heading("Transactions"));
            HtmlTable tx = new HtmlTable("No transactions.", "Type", "Effective", "Premium change", "Note", "By");
            foreach (PolicyTransaction t in detail.Transactions) tx.Add(t.Type, t.EffectiveDate, t.PremiumChange, t.Note, t.CreatedBy);
            sb.Append(tx.ToString());

            sb.Append(Html.Heading("Invoices"));
            HtmlTable inv = new HtmlTable("No invoices.", "Invoice", "Kind", "Installment", "Due", "Amount", "Paid", "Status");
            foreach (Invoice i in detail.Invoices)
            {
                inv.Add(Html.Link(i.InvoiceNo, AreaUrl("billing", "inv", i.Id.ToString())), i.Kind, i.Installment, i.DueDate, i.Amount, i.PaidAmount, i.Status);
            }
            sb.Append(inv.ToString());

            sb.Append(Html.Heading("Claims"));
            HtmlTable cl = new HtmlTable("No claims.", "Claim", "Loss date", "Type", "Status", "Reserve", "Paid");
            foreach (Claim c in detail.Claims)
            {
                cl.Add(Html.Link(c.ClaimNo, AreaUrl("claims", "id", c.Id.ToString())), c.LossDate, c.LossType, c.Status, c.TotalReserve, c.TotalPaid);
            }
            sb.Append(cl.ToString());

            sb.Append(Html.Heading("Underwriting referrals"));
            HtmlTable rf = new HtmlTable("No referrals.", "Created", "Reason", "Status", "Decided by", "Note");
            foreach (Referral r in detail.Referrals) rf.Add(r.CreatedOn, r.Reason, r.Status, r.DecidedBy, r.DecisionNote);
            sb.Append(rf.ToString());

            sb.Append(Html.Heading("Reinsurance cessions"));
            HtmlTable ces = new HtmlTable("No cessions.", "Created", "Kind", "Amount", "Claim id");
            foreach (Cession c in detail.Cessions) ces.Add(c.CreatedOn, c.Kind, c.Amount, c.ClaimId == 0 ? string.Empty : c.ClaimId.ToString());
            sb.Append(ces.ToString());
        }

        private void DrawActions(StringBuilder sb, Policy p)
        {
            string pid = string.Empty;
            if (p.Status == Status.Quoted && Can(Roles.Agent, Roles.Underwriter))
            {
                sb.Append(FieldSet("Bind this quote", pid + Choice("Installments", "inst", PolicyUi.Installments, V("inst", "1"), false) + Button("bind", "Bind policy")));
            }
            if (p.Status == Status.InForce && Can(Roles.Agent, Roles.Underwriter))
            {
                sb.Append(FieldSet("Endorse (change value or deductible)", pid
                    + TextBox("New replacement value", "rv", V("rv", Text.Fmt(detail.Property.ReplacementValue)), 12)
                    + Choice("New deductible", "ded", PolicyUi.Deductibles(), V("ded", Text.Fmt(p.Deductible)), false)
                    + TextBox("Effective (yyyy-mm-dd)", "eff", V("eff", Text.Fmt(App.Clock.Today)), 10)
                    + TextBox("Reason", "ereason", V("ereason", ""), 200) + Button("endorse", "Record endorsement")));
                sb.Append(FieldSet("Cancel policy", pid
                    + TextBox("Cancellation date (yyyy-mm-dd)", "cdate", V("cdate", Text.Fmt(App.Clock.Today)), 10)
                    + TextBox("Reason", "creason", V("creason", ""), 200) + Button("cancel", "Cancel policy")));
                sb.Append(FieldSet("Renew", pid + "<p>Creates the next-term quote from this policy.</p>" + Button("renew", "Create renewal quote")));
            }
            if (p.Status == Status.Cancelled && Can(Roles.Underwriter))
            {
                sb.Append(FieldSet("Reinstate", pid + TextBox("Reason", "ireason", V("ireason", ""), 200) + Button("reinstate", "Reinstate policy")));
            }
        }
    }
}
