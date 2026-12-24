// Reinsurance: quota-share treaties, premium and loss cessions. A treaty applies to a policy when it is
// active on the policy effective date and the property's replacement value exceeds the treaty retention.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class ReinsuranceService : ServiceBase
    {
        public ReinsuranceService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public Treaty FindApplicable(IStore s, Policy p)
        {
            Property prop = s.Require<Property>(p.PropertyId);
            List<Treaty> candidates = s.Find<Treaty>(new Query().Eq("Active", true).Le("EffectiveFrom", p.EffectiveDate)
                .Ge("EffectiveTo", p.EffectiveDate).Asc("TreatyNo"));
            foreach (Treaty t in candidates)
            {
                if (prop.ReplacementValue > t.RetentionLimit) return t;
            }
            return null;
        }

        /// <summary>Cedes a share of a signed premium change (negative for returns). No treaty means nothing to record.</summary>
        public void CedePremium(IStore s, Policy p, decimal premiumChange)
        {
            if (premiumChange == 0m) return;
            Treaty t = FindApplicable(s, p);
            if (t == null) return;
            Cession c = new Cession();
            c.TreatyId = t.Id;
            c.PolicyId = p.Id;
            c.ClaimId = 0;
            c.Kind = "Premium";
            c.Amount = Money.Round(premiumChange * t.CededShare);
            c.CreatedOn = Clock.Now;
            s.Insert(c);
        }

        /// <summary>Records the reinsurer's share of a claim payment, capped by the remaining treaty limit.</summary>
        public decimal CedeLoss(IStore s, Claim claim, decimal paid)
        {
            Policy p = s.Require<Policy>(claim.PolicyId);
            Treaty t = FindApplicable(s, p);
            if (t == null || paid <= 0m) return 0m;
            decimal already = s.Sum<Cession>("Amount", new Query().Eq("TreatyId", t.Id).Eq("Kind", "Loss"));
            decimal share = Money.Round(paid * t.CededShare);
            decimal room = t.TreatyLimit - already;
            if (room <= 0m) return 0m;
            if (share > room) share = room;
            Cession c = new Cession();
            c.TreatyId = t.Id;
            c.PolicyId = p.Id;
            c.ClaimId = claim.Id;
            c.Kind = "Loss";
            c.Amount = share;
            c.CreatedOn = Clock.Now;
            s.Insert(c);
            return share;
        }

        public List<Treaty> Treaties(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Reinsurance, Roles.Underwriter, Roles.Auditor);
            return Store.Find<Treaty>(new Query().Asc("TreatyNo"));
        }

        public int SaveTreaty(Principal caller, Treaty t)
        {
            Authorization.Require(caller, Roles.Reinsurance);
            Validator v = new Validator().Required("Treaty number", t.TreatyNo, 20).Required("Name", t.Name, 80).Required("Reinsurer", t.Reinsurer, 80)
                .That(t.CededShare > 0m && t.CededShare <= 0.9m, "Ceded share must be above 0 and at most 90%")
                .MaxDecimals("Ceded share", t.CededShare, 4)
                .NonNegative("Retention limit", t.RetentionLimit).Positive("Treaty limit", t.TreatyLimit)
                .That(t.EffectiveTo > t.EffectiveFrom, "Effective-to must be after effective-from");
            v.ThrowIfInvalid();
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                Treaty existing = t.Id > 0 ? s.Require<Treaty>(t.Id) : s.First<Treaty>(new Query().Eq("TreatyNo", t.TreatyNo));
                if (existing == null) return s.Insert(t);
                existing.Name = t.Name;
                existing.Reinsurer = t.Reinsurer;
                existing.CededShare = t.CededShare;
                existing.RetentionLimit = t.RetentionLimit;
                existing.TreatyLimit = t.TreatyLimit;
                existing.EffectiveFrom = t.EffectiveFrom;
                existing.EffectiveTo = t.EffectiveTo;
                existing.Active = t.Active;
                if (t.Id > 0) existing.Version = t.Version;
                s.Update(existing);
                return existing.Id;
            });
            Audit.Record(caller.LoginName, "SaveTreaty", "Treaty", id, "OK", t.TreatyNo);
            return id;
        }

        /// <summary>Totals per treaty: premium ceded, loss recoverable, and remaining treaty limit.</summary>
        public List<string[]> TreatyPosition(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Reinsurance, Roles.Auditor);
            List<string[]> rows = new List<string[]>();
            foreach (Treaty t in Store.Find<Treaty>(new Query().Asc("TreatyNo")))
            {
                decimal premium = Store.Sum<Cession>("Amount", new Query().Eq("TreatyId", t.Id).Eq("Kind", "Premium"));
                decimal loss = Store.Sum<Cession>("Amount", new Query().Eq("TreatyId", t.Id).Eq("Kind", "Loss"));
                rows.Add(new string[] { t.TreatyNo, t.Name, Text.Fmt(premium), Text.Fmt(loss), Text.Fmt(t.TreatyLimit - loss) });
            }
            return rows;
        }
    }
}
