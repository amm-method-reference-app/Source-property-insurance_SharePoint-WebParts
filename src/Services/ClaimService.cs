// Claims: FNOL, assignment, activity log, reserves, payments with approval, fraud review, settlement,
// closure, reopening and subrogation recoveries. Reserve and paid totals on the claim row are always
// updated in the same transaction as the ledger row that explains them.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public static class FraudState
    {
        public const string None = "None";
        public const string Review = "Review";
        public const string Cleared = "Cleared";
        public const string Confirmed = "Confirmed";
    }

    public static class ClaimRules
    {
        public static readonly string[] LossTypes = { "Fire", "Water", "Wind", "Hail", "Theft", "Liability", "Other" };
        public static readonly string[] PayCategories = { "Indemnity", "Expense", "Legal" };

        private static readonly Dictionary<string, string[]> transitions = new Dictionary<string, string[]>();

        static ClaimRules()
        {
            transitions[Status.Open] = new string[] { Status.Investigating, Status.Settled, Status.Denied };
            transitions[Status.Investigating] = new string[] { Status.Open, Status.Settled, Status.Denied };
            transitions[Status.Settled] = new string[] { Status.Closed, Status.Reopened };
            transitions[Status.Denied] = new string[] { Status.Closed, Status.Reopened };
            transitions[Status.Closed] = new string[] { Status.Reopened };
            transitions[Status.Reopened] = new string[] { Status.Investigating, Status.Settled, Status.Denied };
        }

        public static void Require(Claim c, string to)
        {
            string[] allowed;
            if (!transitions.TryGetValue(c.Status, out allowed) || Array.IndexOf(allowed, to) < 0)
            {
                throw new BusinessRuleException("Claim " + c.ClaimNo + " cannot move from " + c.Status + " to " + to);
            }
        }

        public static decimal Outstanding(Claim c) { return c.TotalReserve - c.TotalPaid; }
    }

    public sealed class FnolRequest
    {
        public int PolicyId;
        public DateTime LossDate;
        public string LossType;
        public string Description;
    }

    public sealed class ClaimDetail
    {
        public Claim Claim;
        public Policy Policy;
        public List<ClaimActivity> Activity = new List<ClaimActivity>();
        public List<Reserve> Reserves = new List<Reserve>();
        public List<ClaimPayment> Payments = new List<ClaimPayment>();
        public List<Recovery> Recoveries = new List<Recovery>();
        public decimal Outstanding;
    }

    public sealed class ClaimService : ServiceBase
    {
        private readonly ReinsuranceService reinsurance;

        public ClaimService(IStore store, IClock clock, AuditService audit, ReinsuranceService reinsurance) : base(store, clock, audit)
        {
            this.reinsurance = reinsurance;
        }

        public List<Claim> Search(Principal caller, string claimNo, string status, string assignedTo, int policyId, int limit)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager, Roles.Underwriter, Roles.Reinsurance, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(claimNo)) q.Contains("ClaimNo", claimNo.Trim());
            if (!Text.IsBlank(status)) q.Eq("Status", status);
            if (!Text.IsBlank(assignedTo)) q.Eq("AssignedTo", assignedTo);
            if (policyId > 0) q.Eq("PolicyId", policyId);
            q.Desc("ReportedOn").Take(SearchLimit(limit));
            return Store.Find<Claim>(q);
        }

        public ClaimDetail Detail(Principal caller, int claimId)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager, Roles.Underwriter, Roles.Reinsurance, Roles.Auditor);
            ClaimDetail d = new ClaimDetail();
            d.Claim = Store.Require<Claim>(claimId);
            d.Policy = Store.Require<Policy>(d.Claim.PolicyId);
            d.Activity = Store.Find<ClaimActivity>(new Query().Eq("ClaimId", claimId).Desc("CreatedOn"));
            d.Reserves = Store.Find<Reserve>(new Query().Eq("ClaimId", claimId).Asc("CreatedOn"));
            d.Payments = Store.Find<ClaimPayment>(new Query().Eq("ClaimId", claimId).Asc("CreatedOn"));
            d.Recoveries = Store.Find<Recovery>(new Query().Eq("ClaimId", claimId).Asc("Id"));
            d.Outstanding = ClaimRules.Outstanding(d.Claim);
            return d;
        }

        private void Activity(IStore s, int claimId, string kind, string text, Principal caller)
        {
            ClaimActivity a = new ClaimActivity();
            a.ClaimId = claimId;
            a.Kind = kind;
            a.Text = Text.Truncate(text, 400);
            a.CreatedBy = Who(caller);
            a.CreatedOn = Clock.Now;
            s.Insert(a);
        }

        // ---- first notice of loss ------------------------------------------------------------------------

        public int ReportLoss(Principal caller, FnolRequest req)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager, Roles.Agent);
            Validator v = new Validator()
                .That(Array.IndexOf(ClaimRules.LossTypes, req.LossType) >= 0, "Loss type is not valid")
                .Required("Description", req.Description, 400)
                .Date("Loss date", req.LossDate, Clock.Today.AddYears(-2), Clock.Today);
            v.ThrowIfInvalid();
            Policy policy = Store.Require<Policy>(req.PolicyId);
            if (policy.Status == Status.Quoted || policy.Status == Status.Referred || policy.Status == Status.Declined)
            {
                throw new BusinessRuleException("Policy " + policy.PolicyNo + " was never bound");
            }
            if (req.LossDate.Date < policy.EffectiveDate || req.LossDate.Date > policy.ExpirationDate)
            {
                throw new BusinessRuleException("The loss date is outside the policy term " + Text.Fmt(policy.EffectiveDate) + " to " + Text.Fmt(policy.ExpirationDate));
            }
            if (policy.CancelDate.HasValue && req.LossDate.Date > policy.CancelDate.Value.Date)
            {
                throw new BusinessRuleException("The loss date is after the policy was cancelled on " + Text.Fmt(policy.CancelDate));
            }
            int dupes = Store.Count<Claim>(new Query().Eq("PolicyId", policy.Id).Eq("LossDate", req.LossDate.Date).Eq("LossType", req.LossType));
            if (dupes > 0) throw new BusinessRuleException("A claim for this policy, date and loss type already exists");

            decimal initial = Config.Decimal("DefaultInitialReserve");
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                Claim c = new Claim();
                c.ClaimNo = Numbering.Next(s, "Claim", "CLM-", 7);
                c.PolicyId = policy.Id;
                c.LossDate = req.LossDate.Date;
                c.ReportedOn = Clock.Now;
                c.LossType = req.LossType;
                c.Description = req.Description;
                c.Status = Status.Open;
                c.TotalReserve = 0m;
                c.TotalPaid = 0m;
                c.TotalRecovered = 0m;
                c.FraudStatus = FraudState.None;
                c.FraudScore = Fraud(s, c, policy);
                int claimId = s.Insert(c);
                if (c.FraudScore >= Config.Int("FraudReviewScore"))
                {
                    c.FraudStatus = FraudState.Review;
                    s.Update(c);
                }
                ApplyReserve(s, c, "Indemnity", initial, "Initial reserve", caller);
                Activity(s, claimId, "FNOL", c.LossType + " loss reported", caller);
                return claimId;
            });
            Audit.Record(caller.LoginName, "ReportLoss", "Claim", id, "OK", req.LossType);
            return id;
        }

        /// <summary>Fraud indicators scored 0-100. Public so the fraud batch job and tests use the same rule.</summary>
        public int Fraud(IStore s, Claim c, Policy policy)
        {
            int score = 0;
            if ((c.LossDate - policy.EffectiveDate).Days <= 30) score += 25;
            if ((c.ReportedOn.Date - c.LossDate).Days > 30) score += 15;
            Property prop = s.Require<Property>(policy.PropertyId);
            if (c.TotalReserve > prop.ReplacementValue * 0.5m) score += 20;
            int prior = s.Count<Claim>(new Query().Eq("PolicyId", policy.Id).Ne("Id", c.Id));
            if (prior >= 2) score += 20;
            if (c.LossType == "Fire" && !prop.HasSprinkler) score += 10;
            if (c.LossType == "Theft" && (c.LossDate.DayOfWeek == DayOfWeek.Saturday || c.LossDate.DayOfWeek == DayOfWeek.Sunday)) score += 10;
            return Math.Min(score, 100);
        }

        // ---- assignment and activity ---------------------------------------------------------------------

        public void Assign(Principal caller, int claimId, string adjusterLogin)
        {
            Authorization.Require(caller, Roles.ClaimsManager);
            AppUser u = Store.First<AppUser>(new Query().Eq("LoginName", adjusterLogin ?? string.Empty));
            if (u == null || !u.Active) throw new BusinessRuleException("Unknown or inactive adjuster " + adjusterLogin);
            if (!Store.Exists<UserRole>(new Query().Eq("UserId", u.Id).Eq("Role", Roles.Adjuster)))
            {
                throw new BusinessRuleException(adjusterLogin + " is not a claims adjuster");
            }
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                if (c.Status == Status.Closed) throw new BusinessRuleException("A closed claim cannot be reassigned; reopen it first");
                c.AssignedTo = adjusterLogin;
                s.Update(c);
                Activity(s, claimId, "Assign", "Assigned to " + adjusterLogin, caller);
                Notification n = new Notification();
                n.UserLogin = adjusterLogin;
                n.Message = "Claim " + c.ClaimNo + " was assigned to you";
                n.EntityType = "Claim";
                n.EntityId = claimId;
                n.CreatedOn = Clock.Now;
                s.Insert(n);
            });
            Audit.Record(caller.LoginName, "AssignClaim", "Claim", claimId, "OK", adjusterLogin);
        }

        public void AddNote(Principal caller, int claimId, string text)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            new Validator().Required("Note", text, 400).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                s.Require<Claim>(claimId);
                Activity(s, claimId, "Note", text, caller);
            });
            Audit.Record(caller.LoginName, "ClaimNote", "Claim", claimId, "OK", null);
        }

        // ---- reserves ------------------------------------------------------------------------------------

        private void ApplyReserve(IStore s, Claim c, string category, decimal change, string reason, Principal caller)
        {
            decimal newTotal = c.TotalReserve + change;
            if (newTotal < 0m) throw new BusinessRuleException("Reserve cannot be reduced below zero");
            if (newTotal < c.TotalPaid) throw new BusinessRuleException("Reserve cannot be reduced below the amount already paid (" + Money.Format(c.TotalPaid) + ")");
            Reserve r = new Reserve();
            r.ClaimId = c.Id;
            r.Category = category;
            r.Change = change;
            r.RunningTotal = newTotal;
            r.Reason = Text.Truncate(reason, 200);
            r.CreatedBy = Who(caller);
            r.CreatedOn = Clock.Now;
            s.Insert(r);
            c.TotalReserve = newTotal;
            s.Update(c);
        }

        public void ChangeReserve(Principal caller, int claimId, string category, decimal change, string reason)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            Validator v = new Validator().Required("Reason", reason, 200).That(change != 0m, "Reserve change must not be zero")
                .MaxDecimals("Reserve change", change, 2)
                .That(Array.IndexOf(ClaimRules.PayCategories, category) >= 0, "Category must be Indemnity, Expense or Legal");
            v.ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                if (c.Status == Status.Closed || c.Status == Status.Denied) throw new BusinessRuleException("Reserves cannot change on a " + c.Status + " claim");
                decimal limit = new Settings(s).Decimal("ClaimPaymentApprovalThreshold") * 10m;
                if (change > 0m && c.TotalReserve + change > limit && !caller.IsInRole(Roles.ClaimsManager) && !caller.IsInRole(Roles.Admin))
                {
                    throw new BusinessRuleException("Reserves above " + Money.Format(limit) + " need a claims manager");
                }
                ApplyReserve(s, c, category, change, reason, caller);
                Activity(s, claimId, "Reserve", (change > 0m ? "+" : string.Empty) + Money.Format(change) + " " + category + ": " + reason, caller);
            });
            Audit.Record(caller.LoginName, "ChangeReserve", "Claim", claimId, "OK", Money.Format(change));
        }

        // ---- payments --------------------------------------------------------------------------------------

        public int RequestPayment(Principal caller, int claimId, string payee, string category, decimal amount)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            Validator v = new Validator().Required("Payee", payee, 80).Positive("Amount", amount).MaxDecimals("Amount", amount, 2)
                .That(Array.IndexOf(ClaimRules.PayCategories, category) >= 0, "Category must be Indemnity, Expense or Legal");
            v.ThrowIfInvalid();
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                if (c.Status != Status.Open && c.Status != Status.Investigating && c.Status != Status.Settled && c.Status != Status.Reopened)
                {
                    throw new BusinessRuleException("No payments can be requested on a " + c.Status + " claim");
                }
                if (c.FraudStatus == FraudState.Review || c.FraudStatus == FraudState.Confirmed)
                {
                    throw new BusinessRuleException("Payments are blocked while the claim is in fraud " + c.FraudStatus.ToLowerInvariant());
                }
                decimal pending = s.Sum<ClaimPayment>("Amount", new Query().Eq("ClaimId", claimId).In("Status", new object[] { Status.Pending, Status.Approved }));
                if (amount > ClaimRules.Outstanding(c) - pending)
                {
                    throw new BusinessRuleException("Payment exceeds the outstanding reserve " + Money.Format(ClaimRules.Outstanding(c) - pending) + "; raise the reserve first");
                }
                ClaimPayment p = new ClaimPayment();
                p.ClaimId = claimId;
                p.Payee = payee;
                p.Category = category;
                p.Amount = amount;
                p.Status = Status.Pending;
                p.RequestedBy = caller.LoginName;
                p.CreatedOn = Clock.Now;
                int pid = s.Insert(p);
                Activity(s, claimId, "Payment", "Requested " + Money.Format(amount) + " to " + payee, caller);
                return pid;
            });
            Audit.Record(caller.LoginName, "RequestPayment", "Claim", claimId, "OK", Money.Format(amount));
            return id;
        }

        /// <summary>Four-eyes rule: the approver differs from the requester, and amounts above the threshold need a claims manager.</summary>
        public void ApprovePayment(Principal caller, int paymentId)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            Store.InTransaction(delegate(IStore s)
            {
                ClaimPayment p = s.Require<ClaimPayment>(paymentId);
                if (p.Status != Status.Pending) throw new BusinessRuleException("Payment is already " + p.Status);
                if (p.RequestedBy == caller.LoginName) throw new BusinessRuleException("The approver must be a different person than the requester");
                if (p.Amount > new Settings(s).Decimal("ClaimPaymentApprovalThreshold") && !caller.IsInRole(Roles.ClaimsManager) && !caller.IsInRole(Roles.Admin))
                {
                    throw new BusinessRuleException("Payments above " + Money.Format(new Settings(s).Decimal("ClaimPaymentApprovalThreshold")) + " need a claims manager");
                }
                p.Status = Status.Approved;
                p.ApprovedBy = caller.LoginName;
                s.Update(p);
                Activity(s, p.ClaimId, "Payment", "Approved " + Money.Format(p.Amount), caller);
            });
            Audit.Record(caller.LoginName, "ApprovePayment", "Payment", paymentId, "OK", null);
        }

        public void RejectPayment(Principal caller, int paymentId, string reason)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                ClaimPayment p = s.Require<ClaimPayment>(paymentId);
                if (p.Status != Status.Pending && p.Status != Status.Approved) throw new BusinessRuleException("Payment is already " + p.Status);
                p.Status = Status.Rejected;
                s.Update(p);
                Activity(s, p.ClaimId, "Payment", "Rejected: " + reason, caller);
            });
            Audit.Record(caller.LoginName, "RejectPayment", "Payment", paymentId, "OK", reason);
        }

        /// <summary>Issues an approved payment: updates paid total, books the reinsurance share, and logs it, all atomically.</summary>
        public void IssuePayment(Principal caller, int paymentId)
        {
            // Operator: the nightly payment run issues payments that a person has already approved.
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager, Roles.Operator);
            Store.InTransaction(delegate(IStore s)
            {
                ClaimPayment p = s.Require<ClaimPayment>(paymentId);
                if (p.Status != Status.Approved) throw new BusinessRuleException("Only an approved payment can be issued");
                Claim c = s.Require<Claim>(p.ClaimId);
                if (p.Amount > ClaimRules.Outstanding(c)) throw new BusinessRuleException("Payment exceeds the outstanding reserve");
                if (c.FraudStatus == FraudState.Review || c.FraudStatus == FraudState.Confirmed)
                {
                    throw new BusinessRuleException("Payments are blocked while the claim is in fraud " + c.FraudStatus.ToLowerInvariant());
                }
                p.Status = Status.Issued;
                p.IssuedOn = Clock.Now;
                s.Update(p);
                c.TotalPaid += p.Amount;
                s.Update(c);
                decimal ceded = reinsurance.CedeLoss(s, c, p.Amount);
                Activity(s, c.Id, "Payment", "Issued " + Money.Format(p.Amount) + (ceded > 0m ? "; ceded " + Money.Format(ceded) : string.Empty), caller);
            });
            Audit.Record(caller.LoginName, "IssuePayment", "Payment", paymentId, "OK", null);
        }

        // ---- status, settlement, closure -------------------------------------------------------------------

        public void Investigate(Principal caller, int claimId)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            Move(caller, claimId, Status.Investigating, "Investigation started", delegate(Claim c) { });
        }

        public void Settle(Principal caller, int claimId, string note)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            new Validator().Required("Settlement note", note, 200).ThrowIfInvalid();
            Move(caller, claimId, Status.Settled, "Settled: " + note, delegate(Claim c)
            {
                if (c.FraudStatus == FraudState.Review || c.FraudStatus == FraudState.Confirmed)
                {
                    throw new BusinessRuleException("A claim in fraud " + c.FraudStatus.ToLowerInvariant() + " cannot be settled");
                }
                if (c.TotalPaid <= 0m) throw new BusinessRuleException("A claim with no payments cannot be settled; deny it instead");
            });
        }

        public void Deny(Principal caller, int claimId, string reason)
        {
            Authorization.Require(caller, Roles.ClaimsManager);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Move(caller, claimId, Status.Denied, "Denied: " + reason, delegate(Claim c)
            {
                if (c.TotalPaid > 0m) throw new BusinessRuleException("A claim with payments cannot be denied");
            });
        }

        /// <summary>Closes a settled or denied claim; unused reserve is released and open payment requests must be resolved.</summary>
        public void Close(Principal caller, int claimId, string reason)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                ClaimRules.Require(c, Status.Closed);
                if (s.Exists<ClaimPayment>(new Query().Eq("ClaimId", claimId).In("Status", new object[] { Status.Pending, Status.Approved })))
                {
                    throw new BusinessRuleException("Resolve pending payments before closing");
                }
                decimal release = c.TotalPaid - c.TotalReserve;
                if (release < 0m) ApplyReserve(s, c, "Indemnity", release, "Reserve released at closure", caller);
                c.Status = Status.Closed;
                c.CloseReason = reason;
                s.Update(c);
                Activity(s, claimId, "Status", "Closed: " + reason, caller);
            });
            Audit.Record(caller.LoginName, "CloseClaim", "Claim", claimId, "OK", reason);
        }

        public void Reopen(Principal caller, int claimId, string reason)
        {
            Authorization.Require(caller, Roles.ClaimsManager);
            new Validator().Required("Reason", reason, 200).ThrowIfInvalid();
            Move(caller, claimId, Status.Reopened, "Reopened: " + reason, delegate(Claim c) { c.CloseReason = null; });
        }

        private void Move(Principal caller, int claimId, string to, string text, Action<Claim> extraRule)
        {
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                ClaimRules.Require(c, to);
                extraRule(c);
                c.Status = to;
                s.Update(c);
                Activity(s, claimId, "Status", text, caller);
            });
            Audit.Record(caller.LoginName, "Claim" + to, "Claim", claimId, "OK", null);
        }

        // ---- fraud review ----------------------------------------------------------------------------------

        public List<Claim> FraudQueue(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.ClaimsManager, Roles.Auditor);
            return Store.Find<Claim>(new Query().Eq("FraudStatus", FraudState.Review).Desc("FraudScore").Take(SearchLimit(0)));
        }

        public void ReviewFraud(Principal caller, int claimId, bool confirmed, string note)
        {
            Authorization.Require(caller, Roles.ClaimsManager);
            new Validator().Required("Review note", note, 200).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                if (c.FraudStatus != FraudState.Review) throw new BusinessRuleException("Claim " + c.ClaimNo + " is not awaiting fraud review");
                c.FraudStatus = confirmed ? FraudState.Confirmed : FraudState.Cleared;
                s.Update(c);
                Activity(s, claimId, "Fraud", (confirmed ? "Confirmed: " : "Cleared: ") + note, caller);
            });
            Audit.Record(caller.LoginName, confirmed ? "FraudConfirm" : "FraudClear", "Claim", claimId, "OK", note);
        }

        /// <summary>Scores a claim again and puts it in review when the score reaches the threshold. Used by the fraud job.</summary>
        public bool Rescore(Principal caller, int claimId)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.ClaimsManager);
            bool flagged = false;
            Store.InTransaction(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                Policy policy = s.Require<Policy>(c.PolicyId);
                c.FraudScore = Fraud(s, c, policy);
                if (c.FraudStatus == FraudState.None && c.FraudScore >= new Settings(s).Int("FraudReviewScore"))
                {
                    c.FraudStatus = FraudState.Review;
                    Activity(s, claimId, "Fraud", "Flagged for review, score " + c.FraudScore, caller);
                    flagged = true;
                }
                s.Update(c);
            });
            if (flagged) Audit.Record(caller.LoginName, "FraudFlag", "Claim", claimId, "OK", null);
            return flagged;
        }

        // ---- subrogation and recoveries ----------------------------------------------------------------------

        public int OpenRecovery(Principal caller, int claimId, string kind, string party, decimal expected)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            Validator v = new Validator().Required("Party", party, 80).Positive("Expected amount", expected).MaxDecimals("Expected amount", expected, 2)
                .That(kind == "Subrogation" || kind == "Salvage", "Kind must be Subrogation or Salvage");
            v.ThrowIfInvalid();
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                Claim c = s.Require<Claim>(claimId);
                if (c.TotalPaid <= 0m) throw new BusinessRuleException("Recovery needs a paid claim");
                Recovery r = new Recovery();
                r.ClaimId = claimId;
                r.Kind = kind;
                r.Party = party;
                r.Expected = expected;
                r.Recovered = 0m;
                r.Status = Status.Open;
                int rid = s.Insert(r);
                Activity(s, claimId, "Recovery", kind + " opened against " + party + " for " + Money.Format(expected), caller);
                return rid;
            });
            Audit.Record(caller.LoginName, "OpenRecovery", "Claim", claimId, "OK", kind);
            return id;
        }

        public void RecordRecovery(Principal caller, int recoveryId, decimal amount)
        {
            Authorization.RequireAny(caller, Roles.Adjuster, Roles.ClaimsManager);
            new Validator().Positive("Amount", amount).MaxDecimals("Amount", amount, 2).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Recovery r = s.Require<Recovery>(recoveryId);
                if (r.Status != Status.Open) throw new BusinessRuleException("Recovery is " + r.Status);
                if (r.Recovered + amount > r.Expected) throw new BusinessRuleException("Recovered amount would exceed the expected " + Money.Format(r.Expected));
                Claim c = s.Require<Claim>(r.ClaimId);
                if (c.TotalRecovered + amount > c.TotalPaid) throw new BusinessRuleException("Recoveries cannot exceed the amount paid on the claim");
                r.Recovered += amount;
                if (r.Recovered == r.Expected) r.Status = Status.Closed;
                s.Update(r);
                c.TotalRecovered += amount;
                s.Update(c);
                Activity(s, c.Id, "Recovery", "Recovered " + Money.Format(amount) + " from " + r.Party, caller);
            });
            Audit.Record(caller.LoginName, "RecordRecovery", "Recovery", recoveryId, "OK", Money.Format(amount));
        }

        /// <summary>Reserve adequacy: the reserve of an open claim must be at least the configured minimum, or the paid amount if higher.</summary>
        public int TopUpLowReserves(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.ClaimsManager);
            decimal minimum = Config.Decimal("MinimumOpenReserve");
            int changed = 0;
            foreach (Claim candidate in Store.Find<Claim>(new Query().In("Status", new object[] { Status.Open, Status.Investigating, Status.Reopened })))
            {
                if (candidate.TotalReserve >= minimum) continue;
                int id = candidate.Id;
                Store.InTransaction(delegate(IStore s)
                {
                    Claim c = s.Require<Claim>(id);
                    if (c.TotalReserve >= minimum) return;
                    ApplyReserve(s, c, "Indemnity", minimum - c.TotalReserve, "Automatic top-up to minimum open reserve", caller);
                    Activity(s, id, "Reserve", "Reserve raised to " + Money.Format(minimum), caller);
                    changed++;
                });
            }
            return changed;
        }
    }
}
