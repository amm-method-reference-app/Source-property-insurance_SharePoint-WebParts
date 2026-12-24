// Rating, risk scoring, moratoriums and the underwriting referral queue.
// Rules here are the single source of truth; the web parts only display their results.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PropertyInsurance.Core
{
    public sealed class RatingResult
    {
        public decimal Dwelling;
        public decimal Contents;
        public decimal Liability;
        public decimal LiabilityLimit;
        public decimal ContentsLimit;
        public decimal AnnualPremium;
        public int RiskScore;
        public bool ReferralRequired;
        public string ReferralReason;
        public readonly List<string> Factors = new List<string>();
    }

    public sealed class RatingEngine
    {
        public const string DwellingCode = "DWL";
        public const string ContentsCode = "CNT";
        public const string LiabilityCode = "LIA";
        public const decimal LiabilityLimitAmount = 300000m;
        public const decimal ContentsShareOfDwelling = 0.50m;

        private readonly IStore store;
        private readonly Settings config;
        private readonly IClock clock;
        private Dictionary<string, decimal> factors;

        public RatingEngine(IStore store, IClock clock)
        {
            this.store = store;
            this.clock = clock;
            this.config = new Settings(store);
        }

        private void LoadFactors()
        {
            if (factors != null) return;
            factors = new Dictionary<string, decimal>();
            foreach (RatingFactor f in store.Find<RatingFactor>(new Query().Eq("Active", true)))
            {
                factors[f.Category + "|" + f.FactorKey] = f.Factor;
            }
        }

        private decimal Factor(string category, string key)
        {
            LoadFactors();
            decimal value;
            if (!factors.TryGetValue(category + "|" + key, out value))
            {
                throw new BusinessRuleException("No active rating factor for " + category + " = " + key);
            }
            return value;
        }

        public RatingResult Rate(Property p, decimal deductible)
        {
            if (p == null) throw new ArgumentNullException("p");
            RatingResult r = new RatingResult();

            // Risk score: points added for characteristics that drive loss frequency.
            int score = 0;
            int age = clock.Today.Year - p.YearBuilt;
            if (age > 50) score += 10; else if (age > 30) score += 5;
            if (p.Construction == "Frame") score += 10;
            else if (p.Construction == "Superior") score -= 5;
            if (!p.HasSprinkler) score += 5;
            if (p.ProtectionClass >= 7) score += 10;
            if (p.FloodZone == "A" || p.FloodZone == "AE" || p.FloodZone == "V") score += 15;
            if (score < 0) score = 0;
            r.RiskScore = score;

            decimal baseRate = config.Decimal("BaseRatePer1000");
            decimal dwellingBase = Money.Round(p.ReplacementValue / 1000m * baseRate);
            decimal multiplier = 1m;
            multiplier *= Note(r, "Construction", p.Construction, Factor("Construction", p.Construction));
            multiplier *= Note(r, "Protection", p.ProtectionClass.ToString(CultureInfo.InvariantCulture),
                Factor("Protection", p.ProtectionClass.ToString(CultureInfo.InvariantCulture)));
            multiplier *= Note(r, "Sprinkler", p.HasSprinkler ? "Yes" : "No", Factor("Sprinkler", p.HasSprinkler ? "Yes" : "No"));
            multiplier *= Note(r, "Flood", p.FloodZone, Factor("Flood", p.FloodZone));
            multiplier *= Note(r, "Roof", p.Roof, Factor("Roof", p.Roof));
            string dedKey = deductible.ToString("0", CultureInfo.InvariantCulture);
            multiplier *= Note(r, "Deductible", dedKey, Factor("Deductible", dedKey));

            decimal annual = Money.Round(dwellingBase * multiplier);
            if (annual <= 0m) throw new BusinessRuleException("Calculated premium must be greater than zero");

            r.LiabilityLimit = LiabilityLimitAmount;
            r.ContentsLimit = Money.Round(p.ReplacementValue * ContentsShareOfDwelling);
            r.Dwelling = Money.Round(annual * 0.75m);
            r.Contents = Money.Round(annual * 0.15m);
            r.Liability = annual - r.Dwelling - r.Contents;
            r.AnnualPremium = annual;

            if (p.ReplacementValue > config.Decimal("ReferralReplacementValue"))
            {
                r.ReferralRequired = true;
                r.ReferralReason = "Replacement value above referral limit";
            }
            else if (score >= config.Int("ReferralRiskScore"))
            {
                r.ReferralRequired = true;
                r.ReferralReason = "Risk score " + score + " at or above referral score";
            }
            return r;
        }

        private decimal Note(RatingResult r, string category, string key, decimal factor)
        {
            r.Factors.Add(category + " " + key + " x" + factor.ToString("0.0000", CultureInfo.InvariantCulture));
            return factor;
        }
    }

    public sealed class UnderwritingService : ServiceBase
    {
        public UnderwritingService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        /// <summary>Returns the active moratorium covering the property at the effective date, or null.</summary>
        public Moratorium FindMoratorium(Property p, DateTime effective)
        {
            List<Moratorium> rows = Store.Find<Moratorium>(new Query().Eq("Active", true).Eq("State", p.State)
                .Le("StartDate", effective).Ge("EndDate", effective));
            foreach (Moratorium m in rows)
            {
                if (string.IsNullOrEmpty(m.PostalPrefix) || p.Postal.StartsWith(m.PostalPrefix, StringComparison.Ordinal)) return m;
            }
            return null;
        }

        public List<Referral> Queue(Principal caller)
        {
            Authorization.Require(caller, Roles.Underwriter);
            return Store.Find<Referral>(new Query().Eq("Status", Status.Pending).Asc("CreatedOn").Take(SearchLimit(0)));
        }

        /// <summary>Underwriter decision. Approving moves the policy from Referred to Quoted; declining moves it to Declined.</summary>
        public void Decide(Principal caller, int referralId, bool approve, string note)
        {
            Authorization.Require(caller, Roles.Underwriter);
            Validator v = new Validator().Optional("Decision note", note, 200);
            if (!approve) v.Required("Decision note", note, 200);
            v.ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                Referral r = s.Require<Referral>(referralId);
                if (r.Status != Status.Pending) throw new BusinessRuleException("Referral " + referralId + " is already " + r.Status);
                Policy policy = s.Require<Policy>(r.PolicyId);
                if (policy.Status != Status.Referred) throw new BusinessRuleException("Policy " + policy.PolicyNo + " is not awaiting underwriting");
                if (approve && r.RequestedBy == caller.LoginName)
                {
                    throw new BusinessRuleException("A referral must be decided by a different underwriter than the one who requested it");
                }
                r.Status = approve ? Status.Approved : Status.Declined;
                r.DecidedBy = caller.LoginName;
                r.DecidedOn = Clock.Now;
                r.DecisionNote = note;
                s.Update(r);
                policy.Status = approve ? Status.Quoted : Status.Declined;
                s.Update(policy);
                PolicyTransaction t = new PolicyTransaction();
                t.PolicyId = policy.Id;
                t.Type = approve ? "ReferralOK" : "ReferralNo";
                t.EffectiveDate = policy.EffectiveDate;
                t.Note = Text.Truncate(note ?? string.Empty, 200);
                t.CreatedBy = caller.LoginName;
                t.CreatedOn = Clock.Now;
                s.Insert(t);
            });
            Audit.Record(caller.LoginName, approve ? "ReferralApprove" : "ReferralDecline", "Policy", referralId, "OK", note);
        }

        /// <summary>Quote worksheet: rates a stored property without creating a policy.</summary>
        public RatingResult Worksheet(Principal caller, int propertyId, decimal deductible)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Auditor);
            Property p = Store.Require<Property>(propertyId);
            return new RatingEngine(Store, Clock).Rate(p, deductible);
        }

        public List<Moratorium> Moratoriums(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Admin, Roles.Underwriter, Roles.Auditor);
            return Store.Find<Moratorium>(new Query().Asc("StartDate"));
        }

        public List<RatingFactor> RatingFactors(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Admin, Roles.Underwriter, Roles.Auditor);
            return Store.Find<RatingFactor>(new Query().Asc("Category").Asc("FactorKey"));
        }

        public void SaveRatingFactor(Principal caller, RatingFactor input)
        {
            Authorization.Require(caller, Roles.Admin);
            Validator v = new Validator().Required("Category", input.Category, 16).Required("Factor key", input.FactorKey, 16)
                .Positive("Factor", input.Factor).Range("Factor", (int)(input.Factor * 100m), 1, 1000);
            v.ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                RatingFactor existing = s.First<RatingFactor>(new Query().Eq("Category", input.Category).Eq("FactorKey", input.FactorKey));
                if (existing == null)
                {
                    s.Insert(input);
                }
                else
                {
                    existing.Factor = input.Factor;
                    existing.Active = input.Active;
                    s.Update(existing);
                }
            });
            Audit.Record(caller.LoginName, "SaveRatingFactor", "Config", 0, "OK", input.Category + "/" + input.FactorKey);
        }

        public int AddMoratorium(Principal caller, Moratorium m)
        {
            Authorization.Require(caller, Roles.Admin);
            Validator v = new Validator().Required("Name", m.Name, 60).State("State", m.State).Optional("Postal prefix", m.PostalPrefix, 5)
                .Required("Reason", m.Reason, 200).That(m.EndDate >= m.StartDate, "End date must not be before start date");
            v.ThrowIfInvalid();
            int id = Store.InTransaction<int>(delegate(IStore s) { return s.Insert(m); });
            Audit.Record(caller.LoginName, "AddMoratorium", "Config", id, "OK", m.Name);
            return id;
        }
    }
}
