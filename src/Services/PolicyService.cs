// Policy lifecycle: quote -> (referral) -> bind -> endorse / renew / cancel / reinstate / expire.
// Every transition is checked against PolicyRules.CanTransition and written atomically with its billing,
// commission, reinsurance and audit effects.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public static class PolicyRules
    {
        public static readonly decimal[] Deductibles = { 500m, 1000m, 2500m, 5000m };
        public static readonly string[] Products = { "HO3", "HO6", "DP3" };

        private static readonly Dictionary<string, string[]> transitions = new Dictionary<string, string[]>();

        static PolicyRules()
        {
            transitions[Status.Quoted] = new string[] { Status.InForce, Status.Referred, Status.Declined };
            transitions[Status.Referred] = new string[] { Status.Quoted, Status.Declined };
            transitions[Status.InForce] = new string[] { Status.Cancelled, Status.Expired };
            transitions[Status.Cancelled] = new string[] { Status.InForce };
            transitions[Status.Declined] = new string[0];
            transitions[Status.Expired] = new string[0];
        }

        public static bool CanTransition(string from, string to)
        {
            string[] allowed;
            return from != null && transitions.TryGetValue(from, out allowed) && Array.IndexOf(allowed, to) >= 0;
        }

        public static void Require(Policy p, string to)
        {
            if (!CanTransition(p.Status, to))
            {
                throw new BusinessRuleException("Policy " + p.PolicyNo + " cannot move from " + p.Status + " to " + to);
            }
        }

        /// <summary>Premium for the remaining days of the term, pro rata by day.</summary>
        public static decimal ProRata(decimal annual, DateTime termStart, DateTime termEnd, DateTime from)
        {
            int total = (termEnd - termStart).Days;
            if (total <= 0) return 0m;
            int remaining = (termEnd - from).Days;
            if (remaining < 0) remaining = 0;
            if (remaining > total) remaining = total;
            return Money.Round(annual * remaining / total);
        }
    }

    public sealed class QuoteRequest
    {
        public int CustomerId;
        public int PropertyId;
        public string Product = "HO3";
        public DateTime EffectiveDate;
        public decimal Deductible = 1000m;
        public string AgentCode;
        public int RenewalOfId;
    }

    public sealed class PolicyDetail
    {
        public Policy Policy;
        public Customer Customer;
        public Property Property;
        public List<Coverage> Coverages = new List<Coverage>();
        public List<PolicyTransaction> Transactions = new List<PolicyTransaction>();
        public List<Invoice> Invoices = new List<Invoice>();
        public List<Claim> Claims = new List<Claim>();
        public List<Referral> Referrals = new List<Referral>();
        public List<Cession> Cessions = new List<Cession>();
        public decimal Balance;
    }

    public sealed class PolicyService : ServiceBase
    {
        private readonly BillingService billing;
        private readonly ReinsuranceService reinsurance;

        public PolicyService(IStore store, IClock clock, AuditService audit, BillingService billing, ReinsuranceService reinsurance)
            : base(store, clock, audit)
        {
            this.billing = billing;
            this.reinsurance = reinsurance;
        }

        public List<Policy> Search(Principal caller, string policyNo, string status, int customerId, DateTime? expiresBefore, int limit)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Reinsurance, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(policyNo)) q.Contains("PolicyNo", policyNo.Trim());
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (customerId > 0) q.Eq("CustomerId", customerId);
            if (expiresBefore.HasValue) q.Lt("ExpirationDate", expiresBefore.Value);
            q.Desc("EffectiveDate").Take(SearchLimit(limit));
            return Store.Find<Policy>(q);
        }

        public PolicyDetail Detail(Principal caller, int policyId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Reinsurance, Roles.Auditor);
            PolicyDetail d = new PolicyDetail();
            d.Policy = Store.Require<Policy>(policyId);
            d.Customer = Store.Require<Customer>(d.Policy.CustomerId);
            d.Property = Store.Require<Property>(d.Policy.PropertyId);
            d.Coverages = Store.Find<Coverage>(new Query().Eq("PolicyId", policyId).Asc("Code"));
            d.Transactions = Store.Find<PolicyTransaction>(new Query().Eq("PolicyId", policyId).Asc("CreatedOn"));
            d.Invoices = Store.Find<Invoice>(new Query().Eq("PolicyId", policyId).Asc("DueDate"));
            d.Claims = Store.Find<Claim>(new Query().Eq("PolicyId", policyId).Desc("LossDate"));
            d.Referrals = Store.Find<Referral>(new Query().Eq("PolicyId", policyId).Desc("CreatedOn"));
            d.Cessions = Store.Find<Cession>(new Query().Eq("PolicyId", policyId).Asc("CreatedOn"));
            d.Balance = billing.Balance(policyId);
            return d;
        }

        /// <summary>Rates the property and stores a Quoted (or Referred) policy with its coverages.</summary>
        public int Quote(Principal caller, QuoteRequest req)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            Validator v = new Validator()
                .That(Array.IndexOf(PolicyRules.Products, req.Product) >= 0, "Product must be HO3, HO6 or DP3")
                .That(Array.IndexOf(PolicyRules.Deductibles, req.Deductible) >= 0, "Deductible must be 500, 1000, 2500 or 5000")
                .Date("Effective date", req.EffectiveDate, Clock.Today.AddDays(-30), Clock.Today.AddDays(120))
                .Required("Agent code", req.AgentCode, 10);
            v.ThrowIfInvalid();

            Property property = Store.Require<Property>(req.PropertyId);
            if (property.CustomerId != req.CustomerId) throw new BusinessRuleException("The property does not belong to this customer");
            if (property.Status != Status.Active) throw new BusinessRuleException("Property " + property.PropertyNo + " is not active");
            Customer customer = Store.Require<Customer>(req.CustomerId);
            if (customer.Status != Status.Active) throw new BusinessRuleException("Customer " + customer.CustomerNo + " is not active");

            UnderwritingService uw = new UnderwritingService(Store, Clock, Audit);
            Moratorium m = uw.FindMoratorium(property, req.EffectiveDate);
            if (m != null && req.RenewalOfId == 0)
            {
                Audit.Record(caller.LoginName, "Quote", "Property", property.Id, "Denied", "Moratorium " + m.Name);
                throw new BusinessRuleException("New business is suspended in this area: " + m.Name + " (" + m.Reason + ")");
            }

            foreach (Policy existing in Store.Find<Policy>(new Query().Eq("PropertyId", property.Id).In("Status",
                new object[] { Status.InForce, Status.Quoted, Status.Referred })))
            {
                if (existing.Id != req.RenewalOfId && existing.ExpirationDate > req.EffectiveDate && existing.Status == Status.InForce)
                {
                    throw new BusinessRuleException("Property already has in-force policy " + existing.PolicyNo + " for that date");
                }
            }

            RatingResult rating = new RatingEngine(Store, Clock).Rate(property, req.Deductible);
            int policyId = Store.InTransaction<int>(delegate(IStore s)
            {
                Policy p = new Policy();
                p.PolicyNo = Numbering.Next(s, "Policy", req.Product + "-", 7);
                p.CustomerId = req.CustomerId;
                p.PropertyId = req.PropertyId;
                p.Product = req.Product;
                p.Status = rating.ReferralRequired ? Status.Referred : Status.Quoted;
                p.EffectiveDate = req.EffectiveDate.Date;
                p.ExpirationDate = req.EffectiveDate.Date.AddYears(1);
                p.AnnualPremium = rating.AnnualPremium;
                p.Deductible = req.Deductible;
                p.AgentCode = req.AgentCode;
                p.RenewalOfId = req.RenewalOfId;
                p.CreatedOn = Clock.Now;
                p.CreatedBy = caller.LoginName;
                int id = s.Insert(p);
                WriteCoverages(s, id, property, rating);
                Transaction(s, id, req.RenewalOfId > 0 ? "RenewQuote" : "Quote", p.EffectiveDate, rating.AnnualPremium, string.Join("; ", rating.Factors.ToArray()), caller);
                if (rating.ReferralRequired)
                {
                    Referral r = new Referral();
                    r.PolicyId = id;
                    r.Reason = rating.ReferralReason;
                    r.Status = Status.Pending;
                    r.RequestedBy = caller.LoginName;
                    r.CreatedOn = Clock.Now;
                    s.Insert(r);
                }
                return id;
            });
            Audit.Record(caller.LoginName, "Quote", "Policy", policyId, "OK", rating.ReferralRequired ? "Referred: " + rating.ReferralReason : null);
            return policyId;
        }

        private static void WriteCoverages(IStore s, int policyId, Property property, RatingResult rating)
        {
            AddCoverage(s, policyId, RatingEngine.DwellingCode, property.ReplacementValue, rating.Dwelling);
            AddCoverage(s, policyId, RatingEngine.ContentsCode, rating.ContentsLimit, rating.Contents);
            AddCoverage(s, policyId, RatingEngine.LiabilityCode, rating.LiabilityLimit, rating.Liability);
        }

        private static void AddCoverage(IStore s, int policyId, string code, decimal limit, decimal premium)
        {
            Coverage c = new Coverage();
            c.PolicyId = policyId;
            c.Code = code;
            c.LimitAmount = limit;
            c.Premium = premium;
            s.Insert(c);
        }

        private void Transaction(IStore s, int policyId, string type, DateTime effective, decimal change, string note, Principal caller)
        {
            PolicyTransaction t = new PolicyTransaction();
            t.PolicyId = policyId;
            t.Type = type;
            t.EffectiveDate = effective;
            t.PremiumChange = change;
            t.Note = Text.Truncate(note ?? string.Empty, 200);
            t.CreatedBy = Who(caller);
            t.CreatedOn = Clock.Now;
            s.Insert(t);
        }

        /// <summary>Binds a quote: InForce, invoices per the chosen plan, agent commission, reinsurance cession.</summary>
        public void Bind(Principal caller, int policyId, int installments)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            if (installments != 1 && installments != 2 && installments != 4 && installments != 12)
            {
                throw new ValidationException(new string[] { "Installments must be 1, 2, 4 or 12" });
            }
            Store.InTransaction(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                if (p.Status == Status.Referred) throw new BusinessRuleException("Policy " + p.PolicyNo + " is awaiting an underwriting decision");
                PolicyRules.Require(p, Status.InForce);
                if (p.EffectiveDate < Clock.Today.AddDays(-30)) throw new BusinessRuleException("Quote has lapsed; re-quote with a current effective date");
                p.Status = Status.InForce;
                p.BoundOn = Clock.Now;
                s.Update(p);
                Transaction(s, p.Id, "Bind", p.EffectiveDate, 0m, installments + " installment(s)", caller);
                billing.CreateSchedule(s, p, installments);
                billing.AccrueCommission(s, p, p.AnnualPremium);
                reinsurance.CedePremium(s, p, p.AnnualPremium);
                if (p.RenewalOfId > 0)
                {
                    Policy prior = s.Require<Policy>(p.RenewalOfId);
                    Transaction(s, prior.Id, "Renewed", prior.ExpirationDate, 0m, "Renewed by " + p.PolicyNo, caller);
                }
            });
            Audit.Record(caller.LoginName, "Bind", "Policy", policyId, "OK", installments + " installment(s)");
        }

        /// <summary>Mid-term change of replacement value and/or deductible. The pro-rata premium difference is invoiced or refunded.</summary>
        public decimal Endorse(Principal caller, int policyId, decimal newReplacementValue, decimal newDeductible, DateTime effective, string reason)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            new Validator().Positive("Replacement value", newReplacementValue)
                .That(Array.IndexOf(PolicyRules.Deductibles, newDeductible) >= 0, "Deductible must be 500, 1000, 2500 or 5000")
                .Required("Reason", reason, 200).ThrowIfInvalid();
            decimal change = 0m;
            Store.InTransaction(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                if (p.Status != Status.InForce) throw new BusinessRuleException("Only in-force policies can be endorsed");
                if (effective < p.EffectiveDate || effective >= p.ExpirationDate) throw new BusinessRuleException("Endorsement date must fall within the policy term");
                Property prop = s.Require<Property>(p.PropertyId);
                prop.ReplacementValue = newReplacementValue;
                RatingResult rating = new RatingEngine(s, Clock).Rate(prop, newDeductible);
                if (rating.ReferralRequired && !caller.IsInRole(Roles.Underwriter) && !caller.IsInRole(Roles.Admin))
                {
                    throw new BusinessRuleException("This change needs underwriter approval: " + rating.ReferralReason);
                }
                change = PolicyRules.ProRata(rating.AnnualPremium - p.AnnualPremium, p.EffectiveDate, p.ExpirationDate, effective);
                s.Update(prop);
                foreach (Coverage c in s.Find<Coverage>(new Query().Eq("PolicyId", p.Id))) s.Delete<Coverage>(c.Id);
                WriteCoverages(s, p.Id, prop, rating);
                p.AnnualPremium = rating.AnnualPremium;
                p.Deductible = newDeductible;
                s.Update(p);
                Transaction(s, p.Id, "Endorse", effective, change, reason, caller);
                if (change > 0m)
                {
                    billing.AddInvoice(s, p, "Endorse", change, 0, effective.AddDays(Config.Int("InvoiceGraceDays")));
                    billing.AccrueCommission(s, p, change);
                    reinsurance.CedePremium(s, p, change);
                }
                else if (change < 0m)
                {
                    billing.CreditReduction(s, p, -change, "Endorsement " + reason, caller);
                    billing.AccrueCommission(s, p, change);
                    reinsurance.CedePremium(s, p, change);
                }
            });
            Audit.Record(caller.LoginName, "Endorse", "Policy", policyId, "OK", "Premium change " + Money.Format(change));
            return change;
        }

        /// <summary>Cancels mid-term; unearned premium on paid amounts becomes a refund request, open invoices are voided.</summary>
        public decimal Cancel(Principal caller, int policyId, DateTime cancelDate, string reason)
        {
            Authorization.RequireAny(caller, Roles.Underwriter, Roles.Agent);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            decimal refund = 0m;
            Store.InTransaction(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                PolicyRules.Require(p, Status.Cancelled);
                if (cancelDate < p.EffectiveDate || cancelDate > p.ExpirationDate) throw new BusinessRuleException("Cancellation date must fall within the policy term");
                decimal unearned = PolicyRules.ProRata(p.AnnualPremium, p.EffectiveDate, p.ExpirationDate, cancelDate);
                decimal earned = billing.WrittenPremium(s, p.Id) - unearned;
                p.Status = Status.Cancelled;
                p.CancelDate = cancelDate;
                p.CancelReason = reason;
                s.Update(p);
                refund = billing.SettleOnCancel(s, p, earned, caller);
                billing.AccrueCommission(s, p, -unearned);
                reinsurance.CedePremium(s, p, -unearned);
                Transaction(s, p.Id, "Cancel", cancelDate, -unearned, reason, caller);
            });
            Audit.Record(caller.LoginName, "Cancel", "Policy", policyId, "OK", reason + "; refund " + Money.Format(refund));
            return refund;
        }

        /// <summary>Reinstates a cancelled policy within the configured window, re-billing the unearned premium.</summary>
        public void Reinstate(Principal caller, int policyId, string reason)
        {
            Authorization.Require(caller, Roles.Underwriter);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                PolicyRules.Require(p, Status.InForce);
                if (!p.CancelDate.HasValue) throw new BusinessRuleException("Policy has no cancellation date");
                if ((Clock.Today - p.CancelDate.Value.Date).Days > Config.Int("ReinstatementWindowDays"))
                {
                    throw new BusinessRuleException("The reinstatement window has passed; write a new policy instead");
                }
                if (p.ExpirationDate <= Clock.Today) throw new BusinessRuleException("The policy term has already ended");
                decimal unearned = PolicyRules.ProRata(p.AnnualPremium, p.EffectiveDate, p.ExpirationDate, p.CancelDate.Value);
                billing.VoidPendingRefunds(s, p, caller);
                decimal refunded = s.Sum<Refund>("Amount", new Query().Eq("PolicyId", p.Id).Eq("Status", Status.Issued));
                DateTime cancelDate = p.CancelDate.Value;
                p.Status = Status.InForce;
                p.CancelDate = null;
                p.CancelReason = null;
                s.Update(p);
                decimal due = billing.WrittenPremium(s, p.Id) + unearned - billing.NetBilled(s, p.Id);
                if (due > 0m) billing.AddInvoice(s, p, "Reinstate", due, 0, Clock.Today.AddDays(Config.Int("InvoiceGraceDays")));
                billing.AccrueCommission(s, p, unearned);
                reinsurance.CedePremium(s, p, unearned);
                Transaction(s, p.Id, "Reinstate", cancelDate, unearned, reason + (refunded > 0m ? "; refunds already issued " + Money.Format(refunded) : string.Empty), caller);
            });
            Audit.Record(caller.LoginName, "Reinstate", "Policy", policyId, "OK", reason);
        }

        /// <summary>Creates a renewal quote for the next term at current rates. Used by staff and by the renewal job.</summary>
        public int Renew(Principal caller, int policyId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Operator);
            Policy prior = Store.Require<Policy>(policyId);
            if (prior.Status != Status.InForce) throw new BusinessRuleException("Only in-force policies can be renewed");
            if (Store.Exists<Policy>(new Query().Eq("RenewalOfId", policyId).Ne("Status", Status.Declined)))
            {
                throw new BusinessRuleException("Policy " + prior.PolicyNo + " already has a renewal");
            }
            QuoteRequest req = new QuoteRequest();
            req.CustomerId = prior.CustomerId;
            req.PropertyId = prior.PropertyId;
            req.Product = prior.Product;
            req.EffectiveDate = prior.ExpirationDate;
            req.Deductible = prior.Deductible;
            req.AgentCode = prior.AgentCode;
            req.RenewalOfId = prior.Id;
            Principal effective = caller;
            if (caller.IsInRole(Roles.Operator) && !caller.IsInRole(Roles.Agent) && !caller.IsInRole(Roles.Underwriter))
            {
                effective = new Principal();
                effective.UserId = caller.UserId;
                effective.LoginName = caller.LoginName;
                effective.DisplayName = caller.DisplayName;
                effective.Roles.Add(Roles.Agent);
            }
            return Quote(effective, req);
        }

        /// <summary>Marks a policy Expired once its term has ended. Used by the expiration job.</summary>
        public bool Expire(Principal caller, int policyId)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Underwriter);
            bool changed = false;
            Store.InTransaction(delegate(IStore s)
            {
                Policy p = s.Require<Policy>(policyId);
                if (p.Status != Status.InForce || p.ExpirationDate > Clock.Today) return;
                PolicyRules.Require(p, Status.Expired);
                p.Status = Status.Expired;
                s.Update(p);
                Transaction(s, p.Id, "Expire", p.ExpirationDate, 0m, "Term ended", caller);
                changed = true;
            });
            if (changed) Audit.Record(caller.LoginName, "Expire", "Policy", policyId, "OK", null);
            return changed;
        }
    }
}
