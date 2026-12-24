// Billing: installment schedules, payments, reversals, refunds with approval, commissions and aging.
// Methods taking an IStore parameter are called by other services inside their own transaction;
// public methods taking a Principal open their own transaction.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class AgingLine
    {
        public string Bucket;
        public decimal Amount;
        public int Invoices;
    }

    public sealed class BillingService : ServiceBase
    {
        public const string FeeKind = "Fee";
        public static readonly decimal[] AllowedFees = { 0m, 3m };

        public BillingService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        // ---- queries -------------------------------------------------------------------------------------

        public decimal Balance(int policyId)
        {
            decimal total = 0m;
            foreach (Invoice i in Store.Find<Invoice>(new Query().Eq("PolicyId", policyId).Ne("Status", Status.Void)))
            {
                total += i.Amount - i.PaidAmount;
            }
            return total;
        }

        /// <summary>Net premium written: the sum of the signed premium changes recorded on the policy.</summary>
        public decimal WrittenPremium(IStore s, int policyId)
        {
            return s.Sum<PolicyTransaction>("PremiumChange", new Query().Eq("PolicyId", policyId));
        }

        /// <summary>Premium billed (fees excluded, void invoices excluded) less refunds actually issued.</summary>
        public decimal NetBilled(IStore s, int policyId)
        {
            decimal billed = s.Sum<Invoice>("Amount", new Query().Eq("PolicyId", policyId).Ne("Status", Status.Void).Ne("Kind", FeeKind));
            decimal refunded = s.Sum<Refund>("Amount", new Query().Eq("PolicyId", policyId).Eq("Status", Status.Issued));
            return billed - refunded;
        }

        public List<Invoice> SearchInvoices(Principal caller, string status, int policyId, DateTime? dueBefore, int limit)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Agent, Roles.Underwriter, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (policyId > 0) q.Eq("PolicyId", policyId);
            if (dueBefore.HasValue) q.Lt("DueDate", dueBefore.Value);
            q.Asc("DueDate").Take(SearchLimit(limit));
            return Store.Find<Invoice>(q);
        }

        public List<BillingPayment> Payments(Principal caller, int invoiceId)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Auditor);
            return Store.Find<BillingPayment>(new Query().Eq("InvoiceId", invoiceId).Asc("ReceivedOn"));
        }

        public List<Refund> Refunds(Principal caller, string status)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            return Store.Find<Refund>(q.Desc("CreatedOn").Take(SearchLimit(0)));
        }

        public List<Commission> Commissions(Principal caller, string agentCode, string status)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(agentCode)) q.Eq("AgentCode", agentCode);
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            return Store.Find<Commission>(q.Desc("CreatedOn").Take(SearchLimit(0)));
        }

        /// <summary>Open balance bucketed by days past due at asOf.</summary>
        public List<AgingLine> Aging(Principal caller, DateTime asOf)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Auditor);
            string[] names = { "Current", "1-30", "31-60", "61+" };
            AgingLine[] lines = new AgingLine[4];
            for (int i = 0; i < 4; i++)
            {
                lines[i] = new AgingLine();
                lines[i].Bucket = names[i];
            }
            foreach (Invoice inv in Store.Find<Invoice>(new Query().Ne("Status", Status.Void).Ne("Status", Status.Paid)))
            {
                decimal open = inv.Amount - inv.PaidAmount;
                if (open <= 0m) continue;
                int late = (asOf.Date - inv.DueDate.Date).Days;
                int b = late <= 0 ? 0 : late <= 30 ? 1 : late <= 60 ? 2 : 3;
                lines[b].Amount += open;
                lines[b].Invoices++;
            }
            return new List<AgingLine>(lines);
        }

        // ---- schedule, invoices, commission (called inside policy transactions) -----------------------------

        public void CreateSchedule(IStore s, Policy p, int installments)
        {
            PaymentPlan plan = new PaymentPlan();
            plan.PolicyId = p.Id;
            plan.Installments = installments;
            plan.FeePerInstallment = installments > 1 ? 3m : 0m;
            plan.Status = Status.Active;
            s.Insert(plan);

            decimal[] parts = Money.Split(p.AnnualPremium, installments);
            int monthsBetween = 12 / installments;
            for (int i = 0; i < installments; i++)
            {
                AddInvoice(s, p, "Premium", parts[i], i + 1, p.EffectiveDate.AddMonths(i * monthsBetween));
            }
            if (plan.FeePerInstallment > 0m)
            {
                AddInvoice(s, p, FeeKind, plan.FeePerInstallment * installments, 0, p.EffectiveDate);
            }
        }

        public Invoice AddInvoice(IStore s, Policy p, string kind, decimal amount, int installment, DateTime due)
        {
            if (amount <= 0m) throw new BusinessRuleException("An invoice amount must be greater than zero");
            Invoice inv = new Invoice();
            inv.InvoiceNo = Numbering.Next(s, "Invoice", "INV-", 8);
            inv.PolicyId = p.Id;
            inv.Kind = kind;
            inv.Amount = Money.Round(amount);
            inv.PaidAmount = 0m;
            inv.Installment = installment;
            inv.IssuedOn = Clock.Today;
            inv.DueDate = due.Date;
            inv.Status = Status.Open;
            s.Insert(inv);
            return inv;
        }

        public void AccrueCommission(IStore s, Policy p, decimal premiumChange)
        {
            if (premiumChange == 0m) return;
            Commission c = new Commission();
            c.PolicyId = p.Id;
            c.AgentCode = p.AgentCode;
            c.Rate = new Settings(s).Decimal("AgentCommissionRate");
            c.Amount = Money.Round(premiumChange * c.Rate);
            c.Status = Status.Accrued;
            c.CreatedOn = Clock.Now;
            s.Insert(c);
        }

        /// <summary>Reduces unpaid premium invoices (latest due first); any remaining credit becomes a refund request.</summary>
        public void CreditReduction(IStore s, Policy p, decimal amount, string reason, Principal caller)
        {
            decimal remaining = amount;
            List<Invoice> open = s.Find<Invoice>(new Query().Eq("PolicyId", p.Id).Ne("Status", Status.Void).Ne("Status", Status.Paid)
                .Ne("Kind", FeeKind).Desc("DueDate"));
            foreach (Invoice inv in open)
            {
                if (remaining <= 0m) break;
                decimal unpaid = inv.Amount - inv.PaidAmount;
                decimal take = Math.Min(unpaid, remaining);
                if (take <= 0m) continue;
                inv.Amount -= take;
                remaining -= take;
                if (inv.Amount == 0m) inv.Status = Status.Void;
                else if (inv.PaidAmount >= inv.Amount) inv.Status = Status.Paid;
                s.Update(inv);
            }
            if (remaining > 0m) CreateRefund(s, p.Id, remaining, Text.Truncate(reason, 200), caller);
        }

        /// <summary>Closes the premium account of a cancelled policy: stops unpaid invoices, bills any shortfall, refunds any excess.</summary>
        public decimal SettleOnCancel(IStore s, Policy p, decimal earned, Principal caller)
        {
            decimal paid = 0m;
            foreach (Invoice inv in s.Find<Invoice>(new Query().Eq("PolicyId", p.Id).Ne("Status", Status.Void).Ne("Kind", FeeKind)))
            {
                paid += inv.PaidAmount;
                if (inv.Amount > inv.PaidAmount)
                {
                    inv.Amount = inv.PaidAmount;
                    inv.Status = inv.Amount == 0m ? Status.Void : Status.Paid;
                    s.Update(inv);
                }
            }
            if (paid < earned)
            {
                AddInvoice(s, p, "Cancel", earned - paid, 0, Clock.Today.AddDays(new Settings(s).Int("InvoiceGraceDays")));
                return 0m;
            }
            decimal refund = paid - earned;
            if (refund > 0m) CreateRefund(s, p.Id, refund, "Unearned premium on cancellation", caller);
            return refund;
        }

        public void VoidPendingRefunds(IStore s, Policy p, Principal caller)
        {
            foreach (Refund r in s.Find<Refund>(new Query().Eq("PolicyId", p.Id).In("Status", new object[] { Status.Requested, Status.Approved })))
            {
                r.Status = Status.Voided;
                s.Update(r);
            }
        }

        private int CreateRefund(IStore s, int policyId, decimal amount, string reason, Principal caller)
        {
            Refund r = new Refund();
            r.PolicyId = policyId;
            r.Amount = Money.Round(amount);
            r.Reason = reason;
            r.Status = Status.Requested;
            r.RequestedBy = Who(caller);
            r.CreatedOn = Clock.Now;
            return s.Insert(r);
        }

        // ---- payments ------------------------------------------------------------------------------------

        public static void Refresh(Invoice inv, DateTime today, int graceDays)
        {
            if (inv.Status == Status.Void) return;
            if (inv.PaidAmount >= inv.Amount) inv.Status = Status.Paid;
            else if (inv.DueDate.AddDays(graceDays) < today) inv.Status = Status.Overdue;
            else inv.Status = inv.PaidAmount > 0m ? Status.PartPaid : Status.Open;
        }

        public int RecordPayment(Principal caller, int invoiceId, decimal amount, string method, string reference)
        {
            Authorization.Require(caller, Roles.Billing);
            Validator v = new Validator().Positive("Amount", amount).MaxDecimals("Amount", amount, 2)
                .That(method == "Check" || method == "ACH" || method == "Card" || method == "Cash", "Method must be Check, ACH, Card or Cash")
                .Required("Reference", reference, 40);
            v.ThrowIfInvalid();
            int paymentId = Store.InTransaction<int>(delegate(IStore s)
            {
                Invoice inv = s.Require<Invoice>(invoiceId);
                if (inv.Status == Status.Void) throw new BusinessRuleException("Invoice " + inv.InvoiceNo + " is void");
                decimal due = inv.Amount - inv.PaidAmount;
                if (due <= 0m) throw new BusinessRuleException("Invoice " + inv.InvoiceNo + " is already paid");
                if (amount > due) throw new BusinessRuleException("Payment " + Money.Format(amount) + " exceeds the open balance " + Money.Format(due));
                BillingPayment pay = new BillingPayment();
                pay.InvoiceId = inv.Id;
                pay.PolicyId = inv.PolicyId;
                pay.Amount = amount;
                pay.Method = method;
                pay.Reference = reference;
                pay.ReceivedOn = Clock.Now;
                pay.ReceivedBy = caller.LoginName;
                pay.Status = Status.Posted;
                int id = s.Insert(pay);
                inv.PaidAmount += amount;
                Refresh(inv, Clock.Today, new Settings(s).Int("InvoiceGraceDays"));
                s.Update(inv);
                return id;
            });
            Audit.Record(caller.LoginName, "RecordPayment", "Invoice", invoiceId, "OK", Money.Format(amount) + " " + method);
            return paymentId;
        }

        /// <summary>Reverses a posted payment (returned item or charge-back), reopening the invoice.</summary>
        public void ReversePayment(Principal caller, int paymentId, string reason)
        {
            Authorization.Require(caller, Roles.Billing);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                BillingPayment pay = s.Require<BillingPayment>(paymentId);
                if (pay.Status != Status.Posted) throw new BusinessRuleException("Payment is already " + pay.Status);
                Invoice inv = s.Require<Invoice>(pay.InvoiceId);
                pay.Status = Status.Reversed;
                s.Update(pay);
                inv.PaidAmount -= pay.Amount;
                if (inv.PaidAmount < 0m) throw new BusinessRuleException("Reversal would make the paid amount negative");
                if (inv.Status == Status.Void) inv.Status = Status.Open;
                Refresh(inv, Clock.Today, new Settings(s).Int("InvoiceGraceDays"));
                s.Update(inv);
            });
            Audit.Record(caller.LoginName, "ReversePayment", "Payment", paymentId, "OK", reason);
        }

        // ---- refunds ---------------------------------------------------------------------------------------

        public int RequestRefund(Principal caller, int policyId, decimal amount, string reason)
        {
            Authorization.Require(caller, Roles.Billing);
            new Validator().Positive("Amount", amount).MaxDecimals("Amount", amount, 2).Required("Reason", reason, 200).ThrowIfInvalid();
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                decimal paid = s.Sum<Invoice>("PaidAmount", new Query().Eq("PolicyId", policyId));
                decimal refunded = s.Sum<Refund>("Amount", new Query().Eq("PolicyId", policyId).In("Status",
                    new object[] { Status.Requested, Status.Approved, Status.Issued }));
                if (amount > paid - refunded) throw new BusinessRuleException("Refund exceeds the net amount paid on policy " + p.PolicyNo);
                return CreateRefund(s, policyId, amount, reason, caller);
            });
            Audit.Record(caller.LoginName, "RequestRefund", "Refund", id, "OK", Money.Format(amount));
            return id;
        }

        /// <summary>Approves a refund. Above the threshold the approver must differ from the requester.</summary>
        public void ApproveRefund(Principal caller, int refundId)
        {
            Authorization.Require(caller, Roles.Billing);
            Store.InTransaction(delegate(IStore s)
            {
                Refund r = s.Require<Refund>(refundId);
                if (r.Status != Status.Requested) throw new BusinessRuleException("Refund is already " + r.Status);
                if (r.Amount > new Settings(s).Decimal("RefundApprovalThreshold") && r.RequestedBy == caller.LoginName)
                {
                    throw new BusinessRuleException("A refund above " + Money.Format(new Settings(s).Decimal("RefundApprovalThreshold")) + " needs a second approver");
                }
                r.Status = Status.Approved;
                r.ApprovedBy = caller.LoginName;
                s.Update(r);
            });
            Audit.Record(caller.LoginName, "ApproveRefund", "Refund", refundId, "OK", null);
        }

        public void IssueRefund(Principal caller, int refundId)
        {
            Authorization.RequireAny(caller, Roles.Billing, Roles.Operator);
            Store.InTransaction(delegate(IStore s)
            {
                Refund r = s.Require<Refund>(refundId);
                if (r.Status != Status.Approved) throw new BusinessRuleException("Only an approved refund can be issued");
                r.Status = Status.Issued;
                s.Update(r);
            });
            Audit.Record(caller.LoginName, "IssueRefund", "Refund", refundId, "OK", null);
        }

        public void RejectRefund(Principal caller, int refundId, string reason)
        {
            Authorization.Require(caller, Roles.Billing);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Refund r = s.Require<Refund>(refundId);
                if (r.Status != Status.Requested && r.Status != Status.Approved) throw new BusinessRuleException("Refund is already " + r.Status);
                r.Status = Status.Rejected;
                r.ApprovedBy = caller.LoginName;
                s.Update(r);
            });
            Audit.Record(caller.LoginName, "RejectRefund", "Refund", refundId, "OK", reason);
        }

        // ---- commissions, overdue processing ---------------------------------------------------------------

        /// <summary>Pays all accrued commission for an agent; returns the net amount paid.</summary>
        public decimal PayCommissions(Principal caller, string agentCode)
        {
            Authorization.Require(caller, Roles.Billing);
            new Validator().Required("Agent code", agentCode, 10).ThrowIfInvalid();
            decimal net = 0m;
            Store.InTransaction(delegate(IStore s)
            {
                foreach (Commission c in s.Find<Commission>(new Query().Eq("AgentCode", agentCode).Eq("Status", Status.Accrued)))
                {
                    c.Status = Status.Paid;
                    s.Update(c);
                    net += c.Amount;
                }
                if (net < 0m) throw new BusinessRuleException("Net commission for " + agentCode + " is negative; carry forward instead of paying");
            });
            Audit.Record(caller.LoginName, "PayCommissions", "Commission", 0, "OK", agentCode + " " + Money.Format(net));
            return net;
        }

        /// <summary>Marks invoices past due plus grace as Overdue and creates a diary task; returns the number changed.</summary>
        public int MarkOverdue(Principal caller, DateTime asOf)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Billing);
            int grace = Config.Int("InvoiceGraceDays");
            string assignee = Config.Text("OverdueTaskAssignee");
            int changed = 0;
            foreach (Invoice candidate in Store.Find<Invoice>(new Query().In("Status", new object[] { Status.Open, Status.PartPaid }).Lt("DueDate", asOf.Date.AddDays(-grace))))
            {
                int id = candidate.Id;
                Store.InTransaction(delegate(IStore s)
                {
                    Invoice inv = s.Require<Invoice>(id);
                    if (inv.Status != Status.Open && inv.Status != Status.PartPaid) return;
                    inv.Status = Status.Overdue;
                    s.Update(inv);
                    TaskItem t = new TaskItem();
                    t.Title = "Follow up overdue invoice " + inv.InvoiceNo;
                    t.Notes = "Balance " + Money.Format(inv.Amount - inv.PaidAmount);
                    t.EntityType = "Invoice";
                    t.EntityId = inv.Id;
                    t.AssignedTo = assignee;
                    t.DueDate = asOf.Date.AddDays(7);
                    t.Status = Status.Open;
                    t.Priority = 2;
                    t.IsDiary = true;
                    t.CreatedBy = caller.LoginName;
                    t.CreatedOn = Clock.Now;
                    s.Insert(t);
                    changed++;
                });
            }
            return changed;
        }
    }
}
