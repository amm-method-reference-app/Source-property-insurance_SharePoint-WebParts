// Claim web parts: search with first notice of loss, claim detail (assign, notes, reserves, payments, status, recoveries) and fraud queue.
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    internal static class ClaimUi
    {
        public static readonly string[] Statuses = { Status.Open, Status.Investigating, Status.Settled, Status.Denied, Status.Closed, Status.Reopened };
        public static readonly string[] RecoveryKinds = { "Subrogation", "Salvage" };
    }

    public sealed class ClaimSearchPart : PiPart
    {
        private List<Claim> results;

        protected override string AreaKey { get { return "claims"; } }
        protected override string Heading { get { return "Claims"; } }

        protected override void HandleGet()
        {
            if (Param("q") != "1") return;
            results = App.Claims.Search(User, Param("no"), Param("status"), Param("adj"), 0, 50);
        }

        protected override void Act(string action)
        {
            if (action == "search")
            {
                Redirect(Url("q", "1", "no", Value("sno"), "status", Value("sstatus"), "adj", Value("sadj")));
                return;
            }
            if (action != "fnol") return;
            string policyNo = Value("fpolicy");
            List<Policy> found = App.Policies.Search(User, policyNo, string.Empty, 0, null, 5);
            Policy match = null;
            foreach (Policy p in found) if (p.PolicyNo == policyNo) match = p;
            if (match == null) throw new ValidationException(new string[] { "Policy number " + policyNo + " was not found." });
            FnolRequest req = new FnolRequest();
            req.PolicyId = match.Id;
            req.LossDate = Input.Date(Value("floss"), "Loss date");
            req.LossType = Value("ftype");
            req.Description = Value("fdesc");
            int id = App.Claims.ReportLoss(User, req);
            Redirect(AreaUrl("claims", "id", id.ToString()));
        }

        protected override void Draw(StringBuilder sb)
        {
            sb.Append(TextBox("Claim no. contains", "sno", Param("no"), 24));
            sb.Append(Choice("Status", "sstatus", ClaimUi.Statuses, Param("status"), true));
            sb.Append(TextBox("Assigned adjuster (login)", "sadj", Param("adj"), 100));
            sb.Append(Button("search", "Search"));
            if (Param("q") == "1")
            {
                HtmlTable t = new HtmlTable("No claims match.", "Claim", "Loss date", "Type", "Status", "Assigned to", "Reserve", "Paid", "Fraud");
                if (results != null)
                {
                    foreach (Claim c in results)
                    {
                        t.Add(Link(c.ClaimNo, "id", c.Id.ToString()), c.LossDate, c.LossType, c.Status, c.AssignedTo, c.TotalReserve, c.TotalPaid, c.FraudStatus);
                    }
                }
                sb.Append(t.ToString());
                if (results != null && results.Count == 50) sb.Append("<p class=\"pi-note\">Showing the first 50 matches. Narrow the search.</p>");
            }
            if (Can(Roles.Adjuster, Roles.ClaimsManager, Roles.Agent))
            {
                sb.Append(FieldSet("Report a loss (first notice of loss)",
                    TextBox("Policy number", "fpolicy", V("fpolicy", ""), 24) + TextBox("Loss date (yyyy-mm-dd)", "floss", V("floss", ""), 10)
                    + Choice("Loss type", "ftype", ClaimRules.LossTypes, V("ftype", "Water"), false)
                    + TextArea("What happened", "fdesc", V("fdesc", ""), 400) + Button("fnol", "Report loss")));
            }
        }
    }

    public sealed class ClaimDetailPart : PiPart
    {
        private ClaimDetail detail;

        protected override string AreaKey { get { return "claims"; } }
        protected override string Heading { get { return "Claim detail"; } }

        private int ClaimId
        {
            get
            {
                return ParamInt("id");
            }
        }

        protected override void Act(string action)
        {
            int id = PageId;
            switch (action)
            {
                case "assign":
                    App.Claims.Assign(User, id, Value("adjuster"));
                    Ok("Claim assigned.");
                    break;
                case "note":
                    App.Claims.AddNote(User, id, Value("cnote"));
                    Ok("Note added.");
                    break;
                case "reserve":
                    App.Claims.ChangeReserve(User, id, Value("rcat"), Input.Decimal(Value("rchange"), "Reserve change"), Value("rreason"));
                    Ok("Reserve changed.");
                    break;
                case "payreq":
                    App.Claims.RequestPayment(User, id, Value("payee"), Value("pcat"), Input.Decimal(Value("pamount"), "Amount"));
                    Ok("Payment requested. It needs approval by a different person.");
                    break;
                case "approve":
                    App.Claims.ApprovePayment(User, ArgInt("Payment"));
                    Ok("Payment approved.");
                    break;
                case "reject":
                    App.Claims.RejectPayment(User, ArgInt("Payment"), Value("rej" + ActionArg));
                    Ok("Payment rejected.");
                    break;
                case "issue":
                    App.Claims.IssuePayment(User, ArgInt("Payment"));
                    Ok("Payment issued.");
                    break;
                case "investigate":
                    App.Claims.Investigate(User, id);
                    Ok("Claim is now under investigation.");
                    break;
                case "settle":
                    App.Claims.Settle(User, id, Value("snote"));
                    Ok("Claim settled.");
                    break;
                case "deny":
                    App.Claims.Deny(User, id, Value("snote"));
                    Ok("Claim denied.");
                    break;
                case "close":
                    App.Claims.Close(User, id, Value("snote"));
                    Ok("Claim closed.");
                    break;
                case "reopen":
                    App.Claims.Reopen(User, id, Value("snote"));
                    Ok("Claim reopened.");
                    break;
                case "recovery":
                    App.Claims.OpenRecovery(User, id, Value("rkind"), Value("rparty"), Input.Decimal(Value("rexpected"), "Expected amount"));
                    Ok("Recovery opened.");
                    break;
                case "recorded":
                    App.Claims.RecordRecovery(User, ArgInt("Recovery"), Input.Decimal(Value("ramt" + ActionArg), "Amount"));
                    Ok("Recovery recorded.");
                    break;
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            int id = ClaimId;
            if (id == 0)
            {
                sb.Append("<p class=\"pi-empty\">Choose a claim from the search results.</p>");
                return;
            }
            detail = App.Claims.Detail(User, id);
            Claim c = detail.Claim;
            string cid = string.Empty;
            sb.Append(Html.Pairs("Claim", c.ClaimNo, "Status", c.Status, "Policy", detail.Policy.PolicyNo, "Loss date", Text.Fmt(c.LossDate), "Loss type", c.LossType,
                "Description", c.Description, "Assigned to", c.AssignedTo ?? "(unassigned)", "Reserve", Money.Format(c.TotalReserve), "Paid", Money.Format(c.TotalPaid),
                "Outstanding", Money.Format(detail.Outstanding), "Recovered", Money.Format(c.TotalRecovered), "Fraud score", c.FraudScore + " (" + c.FraudStatus + ")"));
            sb.Append("<p>").Append(Html.Link("Policy page", AreaUrl("policies", "id", c.PolicyId.ToString())).Value).Append("</p>");

            DrawStatusActions(sb, c, cid);

            if (Can(Roles.ClaimsManager))
            {
                sb.Append(FieldSet("Assign adjuster", cid + TextBox("Adjuster login", "adjuster", V("adjuster", c.AssignedTo), 100) + Button("assign", "Assign")));
            }
            if (Can(Roles.Adjuster, Roles.ClaimsManager))
            {
                sb.Append(FieldSet("Add note", cid + TextArea("Note", "cnote", "", 400) + Button("note", "Add note")));
                sb.Append(FieldSet("Change reserve (negative reduces)", cid + Choice("Category", "rcat", ClaimRules.PayCategories, V("rcat", "Indemnity"), false)
                    + TextBox("Change", "rchange", V("rchange", ""), 14) + TextBox("Reason", "rreason", V("rreason", ""), 200) + Button("reserve", "Change reserve")));
                sb.Append(FieldSet("Request payment", cid + TextBox("Payee", "payee", V("payee", ""), 80) + Choice("Category", "pcat", ClaimRules.PayCategories, V("pcat", "Indemnity"), false)
                    + TextBox("Amount", "pamount", V("pamount", ""), 14) + Button("payreq", "Request payment")));
                sb.Append(FieldSet("Open recovery", cid + Choice("Kind", "rkind", ClaimUi.RecoveryKinds, V("rkind", "Subrogation"), false)
                    + TextBox("Party", "rparty", V("rparty", ""), 80) + TextBox("Expected amount", "rexpected", V("rexpected", ""), 14) + Button("recovery", "Open recovery")));
            }

            sb.Append(Html.Heading("Payments"));
            HtmlTable pay = new HtmlTable("No payments.", "Id", "Payee", "Category", "Amount", "Status", "Requested by", "Approved by", "Issued", "Action");
            foreach (ClaimPayment p in detail.Payments)
            {
                pay.Add(p.Id, p.Payee, p.Category, p.Amount, p.Status, p.RequestedBy, p.ApprovedBy, p.IssuedOn.HasValue ? Text.Fmt(p.IssuedOn.Value) : string.Empty, new SafeHtml(PaymentButtons(p, cid)));
            }
            sb.Append(pay.ToString());

            sb.Append(Html.Heading("Reserve history"));
            HtmlTable res = new HtmlTable("No reserve changes.", "When", "Category", "Change", "Running total", "Reason", "By");
            foreach (Reserve r in detail.Reserves) res.Add(r.CreatedOn, r.Category, r.Change, r.RunningTotal, r.Reason, r.CreatedBy);
            sb.Append(res.ToString());

            sb.Append(Html.Heading("Recoveries"));
            HtmlTable rec = new HtmlTable("No recoveries.", "Id", "Kind", "Party", "Expected", "Recovered", "Status", "Record amount");
            foreach (Recovery r in detail.Recoveries)
            {
                string form = Can(Roles.Adjuster, Roles.ClaimsManager) && r.Status != Status.Closed
                    ? "<input type=\"text\" name=\"" + Html.Enc(Field("ramt" + r.Id)) + "\" size=\"10\" maxlength=\"14\" aria-label=\"Amount recovered\" /> " + Button("recorded", "Record", r.Id)
                    : string.Empty;
                rec.Add(r.Id, r.Kind, r.Party, r.Expected, r.Recovered, r.Status, new SafeHtml(form));
            }
            sb.Append(rec.ToString());

            sb.Append(Html.Heading("Activity"));
            HtmlTable act = new HtmlTable("No activity.", "When", "Kind", "Text", "By");
            foreach (ClaimActivity a in detail.Activity) act.Add(a.CreatedOn.ToString("yyyy-MM-dd HH:mm"), a.Kind, a.Text, a.CreatedBy);
            sb.Append(act.ToString());
        }

        private string PaymentButtons(ClaimPayment p, string cid)
        {
            if (!Can(Roles.Adjuster, Roles.ClaimsManager)) return string.Empty;
            string rej = "<input type=\"text\" name=\"" + Html.Enc(Field("rej" + p.Id)) + "\" size=\"16\" maxlength=\"200\" aria-label=\"Reject reason\" /> " + Button("reject", "Reject", p.Id);
            if (p.Status == Status.Pending) return Button("approve", "Approve", p.Id) + " " + rej;
            if (p.Status == Status.Approved) return Button("issue", "Issue", p.Id) + " " + rej;
            return string.Empty;
        }

        private void DrawStatusActions(StringBuilder sb, Claim c, string cid)
        {
            if (!Can(Roles.Adjuster, Roles.ClaimsManager)) return;
            StringBuilder b = new StringBuilder(cid);
            b.Append(TextBox("Note or reason (required to settle, deny, close or reopen)", "snote", "", 200));
            if (c.Status == Status.Open || c.Status == Status.Reopened) b.Append(Button("investigate", "Start investigation"));
            if (c.Status == Status.Open || c.Status == Status.Investigating || c.Status == Status.Reopened)
            {
                b.Append(Button("settle", "Settle"));
                if (Can(Roles.ClaimsManager)) b.Append(Button("deny", "Deny"));
            }
            if (c.Status == Status.Settled || c.Status == Status.Denied) b.Append(Button("close", "Close"));
            if ((c.Status == Status.Closed || c.Status == Status.Settled || c.Status == Status.Denied) && Can(Roles.ClaimsManager)) b.Append(Button("reopen", "Reopen"));
            sb.Append(FieldSet("Status", b.ToString()));
        }
    }

    public sealed class FraudQueuePart : PiPart
    {
        private List<Claim> queue;

        protected override string AreaKey { get { return "claims"; } }
        protected override string Heading { get { return "Fraud review queue"; } }

        protected override void HandleGet()
        {
            if (Can(Roles.ClaimsManager, Roles.Auditor)) queue = App.Claims.FraudQueue(User);
        }

        protected override void Act(string action)
        {
            if (action == "confirm" || action == "clear")
            {
                App.Claims.ReviewFraud(User, ArgInt("Claim"), action == "confirm", Value("fnote" + ActionArg));
                Ok(action == "confirm" ? "Fraud confirmed. Payments stay blocked." : "Claim cleared.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.ClaimsManager, Roles.Auditor))
            {
                sb.Append("<p>The fraud queue is visible to claims managers and auditors.</p>");
                return;
            }
            if (queue == null || ActionRan) queue = App.Claims.FraudQueue(User);
            HtmlTable t = new HtmlTable("No claims are waiting for fraud review.", "Claim", "Type", "Status", "Fraud score", "Review");
            foreach (Claim c in queue)
            {
                string form = Can(Roles.ClaimsManager)
                    ? "<input type=\"text\" name=\"" + Html.Enc(Field("fnote" + c.Id)) + "\" size=\"20\" maxlength=\"200\" aria-label=\"Review note\" /> "
                        + Button("confirm", "Confirm fraud", c.Id) + " " + Button("clear", "Clear", c.Id)
                    : string.Empty;
                t.Add(Html.Link(c.ClaimNo, AreaUrl("claims", "id", c.Id.ToString())), c.LossType, c.Status, c.FraudScore, new SafeHtml(form));
            }
            sb.Append(t.ToString());
        }
    }
}
