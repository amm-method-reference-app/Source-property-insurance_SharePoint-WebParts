// Customers, properties, underwriting, the policy lifecycle and billing. Expected premiums are worked out by hand in the
// comments (base 2.50 per 1,000 of replacement value, then the multiplicative factors from the fixture).
using System;
using System.Collections.Generic;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tests
{
    public static class PolicyTests
    {
        // Default property: 300,000 -> base 750.00; Masonry 1.00 x class 4 0.95 x sprinkler 0.90 x flood X 1.00 x Asphalt 1.05 x deductible 1000 1.00
        // = 0.89775 -> 673.3125 -> 673.31.
        private const decimal DefaultPremium = 673.31m;

        private static int NewPropertyFor(Fx fx, int customerId, string postal, decimal value)
        {
            Property p = fx.NewPropertyData(customerId, value);
            p.Postal = postal;
            return fx.App.Customers.AddProperty(fx.Agent, p);
        }

        public static void CustomersAndProperties()
        {
            using (Fx fx = new Fx())
            {
                CustomerService svc = fx.App.Customers;
                int id = fx.MakeCustomer("Rivera");
                Customer c = fx.Store.Get<Customer>(id);
                T.Check("customer number format", c.CustomerNo.Length == 7 && c.CustomerNo.StartsWith("C"));
                T.Equal("new customer is active", Status.Active, c.Status);
                T.Equal("created by caller", "agent1", c.CreatedBy);

                Customer dup = fx.NewCustomerData("Rivera");
                dup.Email = "different@example.test";
                T.Expect<BusinessRuleException>("duplicate by name and postal", "Possible duplicate", () => svc.Create(fx.Agent, dup));
                Customer dupMail = fx.NewCustomerData("Other");
                dupMail.Email = c.Email;
                T.Expect<BusinessRuleException>("duplicate by e-mail", "Possible duplicate", () => svc.Create(fx.Agent, dupMail));

                Customer bad = fx.NewCustomerData("Valid");
                bad.FirstName = "";
                T.Expect<ValidationException>("first name required", "First name", () => svc.Create(fx.Agent, bad));
                Customer badPostal = fx.NewCustomerData("Valid2");
                badPostal.Postal = "7500";
                T.Expect<ValidationException>("postal must be five digits", "five digits", () => svc.Create(fx.Agent, badPostal));
                Customer badState = fx.NewCustomerData("Valid3");
                badState.State = "tx";
                T.Expect<ValidationException>("state must be upper case", "state code", () => svc.Create(fx.Agent, badState));
                Customer young = fx.NewCustomerData("Valid4");
                young.DateOfBirth = fx.Today.AddYears(-10);
                T.Expect<ValidationException>("applicant must be an adult", "Date of birth", () => svc.Create(fx.Agent, young));
                Customer badMail = fx.NewCustomerData("Valid5");
                badMail.Email = "no-at-sign";
                T.Expect<ValidationException>("e-mail format", "e-mail", () => svc.Create(fx.Agent, badMail));
                T.Expect<AccessDeniedException>("adjuster cannot create customers", () => svc.Create(fx.Adj, fx.NewCustomerData("Denied")));
                T.Equal("failed creates leave no rows", 1, fx.Store.Count<Customer>(new Query()));

                for (int i = 1; i <= 3; i++) fx.MakeCustomer("Limited" + i);
                T.Equal("search by last name", 1, svc.Search(fx.Agent, "Rivera", null, null, 0).Count);
                T.Equal("search honours the limit", 2, svc.Search(fx.Agent, "Limited", null, null, 2).Count);
                T.Equal("search by customer number", 1, svc.Search(fx.Agent, null, null, c.CustomerNo, 0).Count);
                T.Equal("search with no match is empty", 0, svc.Search(fx.Agent, "Nobody", null, null, 0).Count);
                T.Expect<AccessDeniedException>("operator cannot search customers", () => svc.Search(fx.Oper, "Rivera", null, null, 0));

                Customer a = svc.Detail(fx.Agent, id).Customer;
                Customer b = svc.Detail(fx.Agent, id).Customer;
                a.Phone = "555-0111";
                svc.Update(fx.Agent, a);
                T.Equal("update saved", "555-0111", fx.Store.Get<Customer>(id).Phone);
                T.Check("version advanced", fx.Store.Get<Customer>(id).Version > b.Version);
                b.Phone = "555-0122";
                T.Expect<ConcurrencyException>("stale update is rejected", () => svc.Update(fx.Agent, b));
                T.Equal("stale update did not overwrite", "555-0111", fx.Store.Get<Customer>(id).Phone);
                T.Check("history records the changes", svc.Detail(fx.Agent, id).History.Count >= 2);

                // properties
                int pid = fx.MakeProperty(id);
                Property p = fx.Store.Get<Property>(pid);
                T.Check("property number format", p.PropertyNo.StartsWith("P") && p.PropertyNo.Length == 7);
                T.Equal("clean modern property scores zero", 0, p.RiskScore);
                Property sameAddress = fx.NewPropertyData(id, 250000m);
                sameAddress.Street = p.Street;
                T.Expect<BusinessRuleException>("duplicate address", "already has property", () => svc.AddProperty(fx.Agent, sameAddress));
                Property badYear = fx.NewPropertyData(id, 250000m);
                badYear.YearBuilt = 1700;
                T.Expect<ValidationException>("year built range", "Year built", () => svc.AddProperty(fx.Agent, badYear));
                Property badValue = fx.NewPropertyData(id, 0m);
                T.Expect<ValidationException>("replacement value positive", "Replacement value", () => svc.AddProperty(fx.Agent, badValue));
                Property badRoof = fx.NewPropertyData(id, 250000m);
                badRoof.Roof = "Thatch";
                T.Expect<ValidationException>("roof list", "Roof must be", () => svc.AddProperty(fx.Agent, badRoof));
                Property badFlood = fx.NewPropertyData(id, 250000m);
                badFlood.FloodZone = "Z";
                T.Expect<ValidationException>("flood zone list", "Flood zone", () => svc.AddProperty(fx.Agent, badFlood));
                T.Expect<BusinessRuleException>("property needs a real customer", "was not found", () => svc.AddProperty(fx.Agent, fx.NewPropertyData(9999, 250000m)));

                Property risky = fx.NewPropertyData(id, 250000m);
                risky.YearBuilt = 1950; risky.Construction = "Frame"; risky.HasSprinkler = false; risky.ProtectionClass = 8; risky.FloodZone = "AE";
                int riskyId = svc.AddProperty(fx.Agent, risky);
                // age 76 +10, Frame +10, no sprinkler +5, class 8 +10, flood AE +15 = 50
                T.Equal("risk score adds up", 50, fx.Store.Get<Property>(riskyId).RiskScore);
                Property edit = fx.Store.Get<Property>(riskyId);
                edit.Construction = "Superior"; edit.HasSprinkler = true; edit.ProtectionClass = 3; edit.FloodZone = "X";
                svc.UpdateProperty(fx.Agent, edit);
                // age +10, Superior -5 = 5
                T.Equal("risk score recomputed on update", 5, fx.Store.Get<Property>(riskyId).RiskScore);
                Property stale = fx.Store.Get<Property>(riskyId);
                stale.Version = stale.Version - 1;
                T.Expect<ConcurrencyException>("stale property update", () => svc.UpdateProperty(fx.Agent, stale));

                // a missing rating factor stops the property being saved
                RatingFactor slate = new RatingFactor();
                slate.Category = "Roof"; slate.FactorKey = "Slate"; slate.Factor = 0.92m; slate.Active = false;
                fx.App.Underwriting.SaveRatingFactor(fx.Admin, slate);
                Property needsSlate = fx.NewPropertyData(id, 250000m);
                needsSlate.Roof = "Slate";
                int before = fx.Store.Count<Property>(new Query());
                T.Expect<BusinessRuleException>("inactive factor blocks the rating", "No active rating factor", () => svc.AddProperty(fx.Agent, needsSlate));
                T.Equal("no property row was added", before, fx.Store.Count<Property>(new Query()));

                CustomerDetail d = svc.Detail(fx.Auditor, id);
                T.Equal("detail lists the properties", 2, d.Properties.Count);
                T.Equal("detail has no policies yet", 0, d.Policies.Count);
            }
        }

        public static void UnderwritingAndRating()
        {
            using (Fx fx = new Fx())
            {
                UnderwritingService uw = fx.App.Underwriting;
                int cust = fx.MakeCustomer();
                int prop = fx.MakeProperty(cust);
                RatingResult r = uw.Worksheet(fx.Agent, prop, 1000m);
                T.Equal("worked premium", DefaultPremium, r.AnnualPremium);
                T.Equal("dwelling share", 504.98m, r.Dwelling);
                T.Equal("contents share", 101.00m, r.Contents);
                T.Equal("liability is the remainder", 67.33m, r.Liability);
                T.Equal("coverage parts add up", r.AnnualPremium, r.Dwelling + r.Contents + r.Liability);
                T.Equal("contents limit is half the dwelling", 150000m, r.ContentsLimit);
                T.Equal("liability limit", 300000m, r.LiabilityLimit);
                T.Check("no referral for a clean risk", !r.ReferralRequired);
                T.Check("factors are listed", r.Factors.Count == 6);
                // 750 x 0.89775 x 1.12 = 754.11 ; x 0.80 = 538.65
                T.Equal("deductible 500 costs more", 754.11m, uw.Worksheet(fx.Agent, prop, 500m).AnnualPremium);
                T.Equal("deductible 5000 costs less", 538.65m, uw.Worksheet(fx.Agent, prop, 5000m).AnnualPremium);
                T.Expect<AccessDeniedException>("billing clerk cannot use the worksheet", () => uw.Worksheet(fx.Bill, prop, 1000m));
                T.Expect<BusinessRuleException>("worksheet needs a stored property", "was not found", () => uw.Worksheet(fx.Agent, 9999, 1000m));

                // factor maintenance
                RatingFactor f = new RatingFactor();
                f.Category = "Roof"; f.FactorKey = "Asphalt"; f.Factor = 1.10m; f.Active = true;
                T.Expect<AccessDeniedException>("only admin saves factors", () => uw.SaveRatingFactor(fx.Uw, f));
                uw.SaveRatingFactor(fx.Admin, f);
                // 750 x 0.855 x 1.10 = 705.375 -> 705.38 (away from zero)
                T.Equal("changed factor changes the premium", 705.38m, uw.Worksheet(fx.Agent, prop, 1000m).AnnualPremium);
                T.Equal("upsert does not add a row", 28, fx.Store.Count<RatingFactor>(new Query()));
                RatingFactor zero = new RatingFactor();
                zero.Category = "Roof"; zero.FactorKey = "Asphalt"; zero.Factor = 0m; zero.Active = true;
                T.Expect<ValidationException>("factor must be positive", "Factor", () => uw.SaveRatingFactor(fx.Admin, zero));
                RatingFactor huge = new RatingFactor();
                huge.Category = "Roof"; huge.FactorKey = "Asphalt"; huge.Factor = 11m; huge.Active = true;
                T.Expect<ValidationException>("factor upper bound", "Factor", () => uw.SaveRatingFactor(fx.Admin, huge));
                f.Factor = 1.05m;
                uw.SaveRatingFactor(fx.Admin, f);
                T.Equal("factor restored", DefaultPremium, uw.Worksheet(fx.Agent, prop, 1000m).AnnualPremium);

                // referral by value
                int bigCust = fx.MakeCustomer();
                int bigProp = fx.MakeProperty(bigCust, 1200000m);
                int bigPolicy = fx.App.Policies.Quote(fx.Uw, fx.Request(bigCust, bigProp, 0));
                Policy big = fx.Store.Get<Policy>(bigPolicy);
                T.Equal("high value is referred", Status.Referred, big.Status);
                // 1,200 x 2.50 = 3,000 x 0.89775 = 2,693.25
                T.Equal("referred premium", 2693.25m, big.AnnualPremium);
                Referral ref1 = fx.Store.First<Referral>(new Query().Eq("PolicyId", bigPolicy));
                T.Equal("referral is pending", Status.Pending, ref1.Status);
                T.Check("referral reason", ref1.Reason.IndexOf("Replacement value", StringComparison.Ordinal) >= 0);
                T.Equal("requested by the quoting underwriter", "uw1", ref1.RequestedBy);
                T.Expect<BusinessRuleException>("referred policy cannot be bound", "awaiting an underwriting decision", () => fx.App.Policies.Bind(fx.Uw, bigPolicy, 1));
                T.Equal("queue shows the referral", 1, uw.Queue(fx.Uw).Count);
                T.Expect<AccessDeniedException>("agent cannot see the queue", () => uw.Queue(fx.Agent));

                // four eyes
                T.Expect<BusinessRuleException>("requester cannot approve their own referral", "different underwriter", () => uw.Decide(fx.Uw, ref1.Id, true, "ok"));
                T.Expect<AccessDeniedException>("agent cannot decide", () => uw.Decide(fx.Agent, ref1.Id, true, "ok"));
                T.Expect<ValidationException>("decline needs a note", "Decision note", () => uw.Decide(fx.Uw2, ref1.Id, false, ""));
                uw.Decide(fx.Uw2, ref1.Id, true, "Inspected, acceptable");
                T.Equal("approval returns the policy to Quoted", Status.Quoted, fx.Store.Get<Policy>(bigPolicy).Status);
                T.Equal("referral approved", Status.Approved, fx.Store.Get<Referral>(ref1.Id).Status);
                T.Equal("decided by", "uw2", fx.Store.Get<Referral>(ref1.Id).DecidedBy);
                T.Expect<BusinessRuleException>("a referral is decided once", "already", () => uw.Decide(fx.Uw2, ref1.Id, true, "again"));
                fx.App.Policies.Bind(fx.Uw, bigPolicy, 1);
                T.Equal("approved quote can be bound", Status.InForce, fx.Store.Get<Policy>(bigPolicy).Status);
                T.Equal("queue is empty again", 0, uw.Queue(fx.Uw2).Count);

                // referral by risk score, then a decline
                int riskCust = fx.MakeCustomer();
                Property risky = fx.NewPropertyData(riskCust, 250000m);
                risky.YearBuilt = 1950; risky.Construction = "Frame"; risky.HasSprinkler = false; risky.ProtectionClass = 8; risky.FloodZone = "AE";
                int riskProp = fx.App.Customers.AddProperty(fx.Agent, risky);
                int riskPolicy = fx.App.Policies.Quote(fx.Agent, fx.Request(riskCust, riskProp, 0));
                T.Equal("risk score referral", Status.Referred, fx.Store.Get<Policy>(riskPolicy).Status);
                Referral ref2 = fx.Store.First<Referral>(new Query().Eq("PolicyId", riskPolicy));
                T.Check("reason names the score", ref2.Reason.IndexOf("Risk score 50", StringComparison.Ordinal) >= 0);
                uw.Decide(fx.Uw, ref2.Id, false, "Too exposed to flood");
                T.Equal("declined", Status.Declined, fx.Store.Get<Policy>(riskPolicy).Status);
                T.Expect<BusinessRuleException>("declined policy cannot be bound", "cannot move", () => fx.App.Policies.Bind(fx.Agent, riskPolicy, 1));
                T.Equal("decision note kept", "Too exposed to flood", fx.Store.Get<Referral>(ref2.Id).DecisionNote);

                // moratorium
                Moratorium m = new Moratorium();
                m.Name = "Test hail moratorium"; m.State = "TX"; m.PostalPrefix = "750"; m.Reason = "Hail season";
                m.StartDate = fx.Today.AddDays(-10); m.EndDate = fx.Today.AddDays(300); m.Active = true;
                T.Expect<AccessDeniedException>("only admin adds moratoriums", () => uw.AddMoratorium(fx.Uw, m));
                Moratorium backwards = new Moratorium();
                backwards.Name = "Backwards"; backwards.State = "TX"; backwards.Reason = "x"; backwards.StartDate = fx.Today; backwards.EndDate = fx.Today.AddDays(-1); backwards.Active = true;
                T.Expect<ValidationException>("end before start", "End date", () => uw.AddMoratorium(fx.Admin, backwards));
                uw.AddMoratorium(fx.Admin, m);
                int blockedCust = fx.MakeCustomer();
                int blockedProp = fx.MakeProperty(blockedCust);
                T.Expect<BusinessRuleException>("moratorium blocks new business", "suspended", () => fx.App.Policies.Quote(fx.Agent, fx.Request(blockedCust, blockedProp, 0)));
                int policiesBefore = fx.Store.Count<Policy>(new Query());
                int otherProp = NewPropertyFor(fx, blockedCust, "76001", 300000m);
                int okPolicy = fx.App.Policies.Quote(fx.Agent, fx.Request(blockedCust, otherProp, 0));
                T.Equal("a different postal prefix is unaffected", policiesBefore + 1, fx.Store.Count<Policy>(new Query()));
                T.Equal("audit shows the denial", 1, fx.Store.Count<AuditEntry>(new Query().Eq("Action", "Quote").Eq("Outcome", "Denied")));
                T.Equal("moratorium list", 1, uw.Moratoriums(fx.Auditor).Count);
                T.Expect<AccessDeniedException>("billing cannot list moratoriums", () => uw.Moratoriums(fx.Bill));
                T.Check("quoted policy exists", okPolicy > 0);
            }
        }

        public static void PolicyLifecycle()
        {
            using (Fx fx = new Fx())
            {
                PolicyService svc = fx.App.Policies;
                int cust = fx.MakeCustomer();
                int prop = fx.MakeProperty(cust);

                QuoteRequest bad = fx.Request(cust, prop, 0);
                bad.Product = "XX";
                T.Expect<ValidationException>("product list", "Product must be", () => svc.Quote(fx.Agent, bad));
                QuoteRequest badDed = fx.Request(cust, prop, 0);
                badDed.Deductible = 750m;
                T.Expect<ValidationException>("deductible list", "Deductible must be", () => svc.Quote(fx.Agent, badDed));
                T.Expect<ValidationException>("effective date too far ahead", "Effective date", () => svc.Quote(fx.Agent, fx.Request(cust, prop, 200)));
                T.Expect<ValidationException>("effective date too far back", "Effective date", () => svc.Quote(fx.Agent, fx.Request(cust, prop, -45)));
                QuoteRequest noAgent = fx.Request(cust, prop, 0);
                noAgent.AgentCode = "";
                T.Expect<ValidationException>("agent code required", "Agent code", () => svc.Quote(fx.Agent, noAgent));
                T.Expect<AccessDeniedException>("claims adjuster cannot quote", () => svc.Quote(fx.Adj, fx.Request(cust, prop, 0)));
                int otherCust = fx.MakeCustomer();
                T.Expect<BusinessRuleException>("property must belong to the customer", "does not belong", () => svc.Quote(fx.Agent, fx.Request(otherCust, prop, 0)));
                T.Equal("failed quotes wrote nothing", 0, fx.Store.Count<Policy>(new Query()));

                int id = svc.Quote(fx.Agent, fx.Request(cust, prop, 0));
                Policy p = fx.Store.Get<Policy>(id);
                T.Equal("quoted", Status.Quoted, p.Status);
                T.Check("policy number prefix", p.PolicyNo.StartsWith("HO3-"));
                T.Equal("term is one year", p.EffectiveDate.AddYears(1), p.ExpirationDate);
                T.Equal("premium", DefaultPremium, p.AnnualPremium);
                PolicyDetail det = svc.Detail(fx.Adj, id);
                T.Equal("three coverages", 3, det.Coverages.Count);
                decimal parts = 0m;
                foreach (Coverage cv in det.Coverages) parts += cv.Premium;
                T.Equal("coverage premiums add up", p.AnnualPremium, parts);
                T.Equal("quote transaction", "Quote", det.Transactions[0].Type);
                T.Equal("nothing billed before bind", 0, det.Invoices.Count);
                T.Expect<AccessDeniedException>("operator cannot view policies", () => svc.Detail(fx.Oper, id));

                T.Expect<ValidationException>("installments list", "Installments must be", () => svc.Bind(fx.Agent, id, 3));
                T.Expect<AccessDeniedException>("billing cannot bind", () => svc.Bind(fx.Bill, id, 1));
                svc.Bind(fx.Agent, id, 4);
                T.Equal("bound", Status.InForce, fx.Store.Get<Policy>(id).Status);
                T.Check("bound on is set", fx.Store.Get<Policy>(id).BoundOn.HasValue);
                T.Expect<BusinessRuleException>("cannot bind twice", "cannot move", () => svc.Bind(fx.Agent, id, 4));
                List<Invoice> premium = fx.Store.Find<Invoice>(new Query().Eq("PolicyId", id).Eq("Kind", "Premium").Asc("Installment"));
                T.Equal("four premium invoices", 4, premium.Count);
                T.Equal("premium invoices add up", DefaultPremium, fx.SumPremiumInvoices(id));
                T.Equal("first instalment is due on the effective date", fx.Today, premium[0].DueDate);
                T.Equal("second instalment is three months later", fx.Today.AddMonths(3), premium[1].DueDate);
                T.Equal("rounding goes to the last instalment", 168.35m, premium[3].Amount);
                Invoice fee = fx.Store.First<Invoice>(new Query().Eq("PolicyId", id).Eq("Kind", "Fee"));
                T.Equal("instalment fee", 12.00m, fee.Amount);
                T.Equal("payment plan stored", 4, fx.Store.First<PaymentPlan>(new Query().Eq("PolicyId", id)).Installments);
                Commission com = fx.Store.First<Commission>(new Query().Eq("PolicyId", id));
                T.Equal("commission accrued at 15%", 101.00m, com.Amount);
                T.Equal("balance includes the fee", DefaultPremium + 12.00m, fx.App.Billing.Balance(id));

                int one = fx.BoundPolicy(1, 0);
                T.Equal("single payment has one invoice", 1, fx.Store.Count<Invoice>(new Query().Eq("PolicyId", one)));
                int twelve = fx.BoundPolicy(12, 0);
                T.Equal("monthly plan fee", 36.00m, fx.Store.First<Invoice>(new Query().Eq("PolicyId", twelve).Eq("Kind", "Fee")).Amount);
                T.Equal("monthly premium adds up", DefaultPremium, fx.SumPremiumInvoices(twelve));

                T.Expect<BusinessRuleException>("second in-force policy on the property", "already has in-force policy", () => svc.Quote(fx.Agent, fx.Request(cust, prop, 0)));

                int lapsing = fx.QuotedPolicy(-29);
                fx.Clock.AdvanceDays(3);
                T.Expect<BusinessRuleException>("a lapsed quote must be re-quoted", "lapsed", () => svc.Bind(fx.Agent, lapsing, 1));
                fx.Clock.Set(Fx.Start);

                // endorsement
                int e = fx.BoundPolicy(1, 0);
                Policy before = fx.Store.Get<Policy>(e);
                T.Expect<ValidationException>("endorsement reason", "Reason", () => svc.Endorse(fx.Agent, e, 400000m, 1000m, fx.Today, ""));
                T.Expect<BusinessRuleException>("endorsement date inside the term", "within the policy term", () => svc.Endorse(fx.Agent, e, 400000m, 1000m, fx.Today.AddYears(2), "x"));
                T.Expect<BusinessRuleException>("quoted policies cannot be endorsed", "Only in-force", () => svc.Endorse(fx.Agent, fx.QuotedPolicy(0), 400000m, 1000m, fx.Today, "x"));
                T.Expect<BusinessRuleException>("large change needs an underwriter", "underwriter approval", () => svc.Endorse(fx.Agent, e, 2000000m, 1000m, fx.Today, "Rebuild"));
                T.Equal("refused endorsement changed nothing", before.AnnualPremium, fx.Store.Get<Policy>(e).AnnualPremium);
                T.Equal("property value unchanged", 300000m, fx.Store.Get<Property>(before.PropertyId).ReplacementValue);
                // 400 x 2.50 = 1,000 x 0.89775 = 897.75 ; difference 224.44 for the full term
                decimal up = svc.Endorse(fx.Agent, e, 400000m, 1000m, fx.Today, "Rebuild cost increase");
                T.Equal("increase is invoiced", 224.44m, up);
                T.Equal("new annual premium", 897.75m, fx.Store.Get<Policy>(e).AnnualPremium);
                T.Equal("endorsement invoice", 224.44m, fx.Store.First<Invoice>(new Query().Eq("PolicyId", e).Eq("Kind", "Endorse")).Amount);
                T.Equal("written premium follows", 897.75m, fx.App.Billing.WrittenPremium(fx.Store, e));
                T.Equal("coverages replaced, not duplicated", 3, fx.Store.Count<Coverage>(new Query().Eq("PolicyId", e)));
                // 200 x 2.50 = 500 x 0.89775 = 448.875 -> 448.88 ; difference -449.... computed against 897.75
                decimal down = svc.Endorse(fx.Agent, e, 200000m, 1000m, fx.Today, "Value reduced");
                T.Equal("decrease", -448.87m, down);
                T.Equal("annual premium after decrease", 448.88m, fx.Store.Get<Policy>(e).AnnualPremium);
                int mid = fx.BoundPolicy(1, 0);
                // mid-term: remaining 292 of 365 days -> 224.44 x 292 / 365 = 179.552 -> 179.55
                T.Equal("pro-rata endorsement", 179.55m, svc.Endorse(fx.Agent, mid, 400000m, 1000m, fx.Today.AddDays(73), "Mid-term"));

                // cancellation with a refund
                int c1 = fx.BoundPolicy(1, -20);
                Policy c1p = fx.Store.Get<Policy>(c1);
                T.Expect<ValidationException>("cancel reason", "Reason", () => svc.Cancel(fx.Uw, c1, fx.Today, ""));
                T.Expect<AccessDeniedException>("adjuster cannot cancel", () => svc.Cancel(fx.Adj, c1, fx.Today, "x"));
                T.Expect<BusinessRuleException>("cancel date inside the term", "within the policy term", () => svc.Cancel(fx.Uw, c1, fx.Today.AddYears(3), "x"));
                T.Expect<BusinessRuleException>("quoted policy cannot be cancelled", "cannot move", () => svc.Cancel(fx.Uw, fx.QuotedPolicy(0), fx.Today, "x"));
                Invoice inv = fx.FirstInvoice(c1);
                fx.App.Billing.RecordPayment(fx.Bill, inv.Id, DefaultPremium, "Check", "CHK-1");
                decimal unearned = PolicyRules.ProRata(DefaultPremium, c1p.EffectiveDate, c1p.ExpirationDate, fx.Today);
                decimal earned = DefaultPremium - unearned;
                decimal refund = svc.Cancel(fx.Uw, c1, fx.Today, "Customer request");
                T.Equal("refund equals the unearned premium", unearned, refund);
                T.Equal("cancelled", Status.Cancelled, fx.Store.Get<Policy>(c1).Status);
                Refund rf = fx.Store.First<Refund>(new Query().Eq("PolicyId", c1));
                T.Equal("refund requested", Status.Requested, rf.Status);
                T.Equal("refund amount", unearned, rf.Amount);
                T.Equal("written premium is the earned part", earned, fx.App.Billing.WrittenPremium(fx.Store, c1));
                T.Expect<BusinessRuleException>("cancelled cannot be cancelled again", "cannot move", () => svc.Cancel(fx.Uw, c1, fx.Today, "again"));

                // reinstatement after a paid cancellation: the refund is voided and nothing is re-billed
                T.Expect<AccessDeniedException>("agent cannot reinstate", () => svc.Reinstate(fx.Agent, c1, "x"));
                fx.Clock.AdvanceDays(10);
                svc.Reinstate(fx.Uw, c1, "Customer paid the arrears");
                T.Equal("reinstated", Status.InForce, fx.Store.Get<Policy>(c1).Status);
                T.Check("cancel date cleared", !fx.Store.Get<Policy>(c1).CancelDate.HasValue);
                T.Equal("pending refund voided", Status.Voided, fx.Store.Get<Refund>(rf.Id).Status);
                T.Equal("written premium restored", DefaultPremium, fx.App.Billing.WrittenPremium(fx.Store, c1));
                T.Equal("nothing owed after a paid reinstatement", 0m, fx.App.Billing.Balance(c1));
                T.Expect<BusinessRuleException>("in-force policy cannot be reinstated", "cannot move", () => svc.Reinstate(fx.Uw, c1, "x"));
                fx.Clock.Set(Fx.Start);

                // unpaid cancellation, then reinstatement re-bills the unearned premium
                int c2 = fx.BoundPolicy(1, -20);
                Policy c2p = fx.Store.Get<Policy>(c2);
                decimal unearned2 = PolicyRules.ProRata(DefaultPremium, c2p.EffectiveDate, c2p.ExpirationDate, fx.Today);
                decimal earned2 = DefaultPremium - unearned2;
                T.Equal("unpaid cancellation refunds nothing", 0m, svc.Cancel(fx.Uw, c2, fx.Today, "Non-payment"));
                T.Equal("the earned part is billed", earned2, fx.Store.First<Invoice>(new Query().Eq("PolicyId", c2).Eq("Kind", "Cancel")).Amount);
                T.Equal("the original invoice is voided", Status.Void, fx.FirstInvoice(c2).Status);
                T.Equal("balance is the earned part", earned2, fx.App.Billing.Balance(c2));
                svc.Reinstate(fx.Uw, c2, "Arrears cleared");
                T.Equal("reinstatement invoice is the unearned part", unearned2, fx.Store.First<Invoice>(new Query().Eq("PolicyId", c2).Eq("Kind", "Reinstate")).Amount);
                T.Equal("balance is the full premium again", DefaultPremium, fx.App.Billing.Balance(c2));

                // reinstatement window
                int c3 = fx.BoundPolicy(1, -20);
                svc.Cancel(fx.Uw, c3, fx.Today, "Test");
                fx.Clock.AdvanceDays(31);
                T.Expect<BusinessRuleException>("window closed", "window has passed", () => svc.Reinstate(fx.Uw, c3, "Too late"));
                T.Equal("still cancelled", Status.Cancelled, fx.Store.Get<Policy>(c3).Status);
                fx.Clock.Set(Fx.Start);

                // renewal: the quote window is 120 days, so move the clock to 60 days before expiry
                int r1 = fx.BoundPolicy(1, 0);
                int r2 = fx.BoundPolicy(1, 0);
                fx.Clock.AdvanceDays(305);
                T.Expect<AccessDeniedException>("adjuster cannot renew", () => svc.Renew(fx.Adj, r1));
                int renewal = svc.Renew(fx.Agent, r1);
                Policy rp = fx.Store.Get<Policy>(renewal);
                T.Equal("renewal is a quote", Status.Quoted, rp.Status);
                T.Equal("renewal starts at expiry", fx.Store.Get<Policy>(r1).ExpirationDate, rp.EffectiveDate);
                T.Equal("renewal points back", r1, rp.RenewalOfId);
                T.Equal("renewal transaction", "RenewQuote", fx.Store.First<PolicyTransaction>(new Query().Eq("PolicyId", renewal)).Type);
                T.Expect<BusinessRuleException>("only one renewal", "already has a renewal", () => svc.Renew(fx.Agent, r1));
                svc.Bind(fx.Agent, renewal, 1);
                T.Equal("prior policy notes the renewal", 1, fx.Store.Count<PolicyTransaction>(new Query().Eq("PolicyId", r1).Eq("Type", "Renewed")));
                int opRenewal = svc.Renew(fx.Oper, r2);
                T.Equal("operator renewals are created by the operator", "oper1", fx.Store.Get<Policy>(opRenewal).CreatedBy);
                T.Expect<BusinessRuleException>("only in-force policies renew", "Only in-force", () => svc.Renew(fx.Agent, fx.QuotedPolicy(0)));
                fx.Clock.Set(Fx.Start);

                // expiry
                int x = fx.BoundPolicy(1, 0);
                T.Check("not yet expired", !svc.Expire(fx.Oper, x));
                T.Expect<AccessDeniedException>("agent cannot expire", () => svc.Expire(fx.Agent, x));
                fx.Clock.AdvanceDays(366);
                T.Check("expired once the term has ended", svc.Expire(fx.Oper, x));
                T.Equal("status expired", Status.Expired, fx.Store.Get<Policy>(x).Status);
                T.Check("expiry is idempotent", !svc.Expire(fx.Oper, x));
                T.Expect<BusinessRuleException>("expired policy cannot be cancelled", "cannot move", () => svc.Cancel(fx.Uw, x, fx.Today.AddDays(-5), "x"));
                fx.Clock.Set(Fx.Start);

                // search
                T.Check("search finds by number", svc.Search(fx.Agent, fx.Store.Get<Policy>(x).PolicyNo, null, 0, null, 0).Count == 1);
                T.Check("search by status", svc.Search(fx.Auditor, null, Status.Expired, 0, null, 0).Count == 1);
                T.Expect<AccessDeniedException>("operator cannot search policies", () => svc.Search(fx.Oper, null, null, 0, null, 0));
            }
        }

        public static void BillingAndRefunds()
        {
            using (Fx fx = new Fx())
            {
                BillingService bs = fx.App.Billing;
                int pol = fx.BoundPolicy(1, 0);
                Invoice inv = fx.FirstInvoice(pol);
                T.Equal("invoice amount", DefaultPremium, inv.Amount);
                T.Equal("invoice open", Status.Open, inv.Status);
                T.Expect<AccessDeniedException>("agent cannot record payments", () => bs.RecordPayment(fx.Agent, inv.Id, 10m, "Check", "R1"));
                T.Expect<ValidationException>("amount must be positive", "Amount", () => bs.RecordPayment(fx.Bill, inv.Id, 0m, "Check", "R1"));
                T.Expect<ValidationException>("amount has two decimals", "decimal", () => bs.RecordPayment(fx.Bill, inv.Id, 1.005m, "Check", "R1"));
                T.Expect<ValidationException>("payment method list", "Method must be", () => bs.RecordPayment(fx.Bill, inv.Id, 10m, "Bitcoin", "R1"));
                T.Expect<ValidationException>("reference required", "Reference", () => bs.RecordPayment(fx.Bill, inv.Id, 10m, "Check", ""));
                T.Expect<BusinessRuleException>("overpayment refused", "exceeds the open balance", () => bs.RecordPayment(fx.Bill, inv.Id, DefaultPremium + 0.01m, "Check", "R1"));
                T.Equal("failed payments wrote nothing", 0, fx.Store.Count<BillingPayment>(new Query()));

                int part = bs.RecordPayment(fx.Bill, inv.Id, 200.00m, "Check", "CHK-100");
                T.Equal("part paid", Status.PartPaid, fx.Store.Get<Invoice>(inv.Id).Status);
                T.Equal("balance after part payment", 473.31m, bs.Balance(pol));
                bs.RecordPayment(fx.Bill, inv.Id, 473.31m, "ACH", "ACH-1");
                T.Equal("paid in full", Status.Paid, fx.Store.Get<Invoice>(inv.Id).Status);
                T.Equal("balance is zero", 0m, bs.Balance(pol));
                T.Expect<BusinessRuleException>("a paid invoice takes no more", "already paid", () => bs.RecordPayment(fx.Bill, inv.Id, 1m, "Cash", "X"));
                T.Equal("payments listed", 2, bs.Payments(fx.Auditor, inv.Id).Count);
                T.Expect<AccessDeniedException>("agent cannot list payments", () => bs.Payments(fx.Agent, inv.Id));

                bs.ReversePayment(fx.Bill, part, "Returned cheque");
                T.Equal("payment reversed", Status.Reversed, fx.Store.Get<BillingPayment>(part).Status);
                T.Equal("invoice reopened", 473.31m, fx.Store.Get<Invoice>(inv.Id).PaidAmount);
                T.Equal("invoice part paid again", Status.PartPaid, fx.Store.Get<Invoice>(inv.Id).Status);
                T.Equal("balance restored by the reversal", 200.00m, bs.Balance(pol));
                T.Expect<BusinessRuleException>("reverse only once", "already Reversed", () => bs.ReversePayment(fx.Bill, part, "again"));
                T.Expect<ValidationException>("reversal reason", "Reason", () => bs.ReversePayment(fx.Bill, part, ""));
            }

            using (Fx fx = new Fx())
            {
                // overdue processing and ageing: due 20 days ago, grace 15 days
                BillingService bs = fx.App.Billing;
                int pol = fx.BoundPolicy(1, -20);
                T.Equal("one invoice is overdue after grace", 1, bs.MarkOverdue(fx.Oper, fx.Today));
                T.Equal("status overdue", Status.Overdue, fx.FirstInvoice(pol).Status);
                TaskItem diary = fx.Store.First<TaskItem>(new Query().Eq("EntityType", "Invoice"));
                T.Check("a diary task was created", diary != null && diary.IsDiary);
                T.Equal("assigned to the configured clerk", "billing1", diary.AssignedTo);
                T.Equal("second run changes nothing", 0, bs.MarkOverdue(fx.Oper, fx.Today));
                T.Equal("no duplicate task", 1, fx.Store.Count<TaskItem>(new Query().Eq("EntityType", "Invoice")));
                T.Expect<AccessDeniedException>("agent cannot run overdue marking", () => bs.MarkOverdue(fx.Agent, fx.Today));

                List<AgingLine> now = bs.Aging(fx.Bill, fx.Today);
                T.Equal("four buckets", 4, now.Count);
                T.Equal("bucket 1-30", DefaultPremium, now[1].Amount);
                T.Equal("bucket 1-30 count", 1, now[1].Invoices);
                T.Equal("current bucket empty", 0m, now[0].Amount);
                T.Equal("31-60 bucket after a month", DefaultPremium, bs.Aging(fx.Auditor, fx.Today.AddDays(30))[2].Amount);
                T.Equal("61+ bucket later", DefaultPremium, bs.Aging(fx.Auditor, fx.Today.AddDays(60))[3].Amount);
                T.Equal("before the due date it is current", DefaultPremium, bs.Aging(fx.Auditor, fx.Today.AddDays(-30))[0].Amount);
                T.Expect<AccessDeniedException>("agent cannot read ageing", () => bs.Aging(fx.Agent, fx.Today));
                Invoice found = bs.SearchInvoices(fx.Agent, Status.Overdue, 0, null, 0)[0];
                T.Equal("invoice search by status", pol, found.PolicyId);
                T.Equal("partial payment keeps an overdue invoice overdue", Status.Overdue, ApplyPartial(fx, found.Id).Status);
            }

            using (Fx fx = new Fx())
            {
                // refunds: 600 x 2.50 = 1,500 x 0.89775 = 1,346.625 -> 1,346.63
                BillingService bs = fx.App.Billing;
                int cust = fx.MakeCustomer();
                int prop = fx.MakeProperty(cust, 600000m);
                int pol = fx.App.Policies.Quote(fx.Agent, fx.Request(cust, prop, 0));
                fx.App.Policies.Bind(fx.Agent, pol, 1);
                Invoice inv = fx.FirstInvoice(pol);
                T.Equal("large policy premium", 1346.63m, inv.Amount);
                bs.RecordPayment(fx.Bill, inv.Id, inv.Amount, "Check", "CHK-9");

                T.Expect<BusinessRuleException>("refund above the amount paid", "exceeds the net amount paid", () => bs.RequestRefund(fx.Bill, pol, 1500m, "Too much"));
                T.Expect<AccessDeniedException>("agent cannot request refunds", () => bs.RequestRefund(fx.Agent, pol, 10m, "x"));
                T.Expect<ValidationException>("refund reason", "Reason", () => bs.RequestRefund(fx.Bill, pol, 10m, ""));
                int big = bs.RequestRefund(fx.Bill, pol, 1200m, "Overpayment on another account");
                T.Equal("refund requested", Status.Requested, fx.Store.Get<Refund>(big).Status);
                T.Expect<BusinessRuleException>("requester cannot approve a large refund", "second approver", () => bs.ApproveRefund(fx.Bill, big));
                T.Expect<BusinessRuleException>("a requested refund cannot be issued", "Only an approved refund", () => bs.IssueRefund(fx.Bill, big));
                bs.ApproveRefund(fx.Bill2, big);
                T.Equal("approved by the second clerk", "billing2", fx.Store.Get<Refund>(big).ApprovedBy);
                bs.IssueRefund(fx.Oper, big);
                T.Equal("issued", Status.Issued, fx.Store.Get<Refund>(big).Status);
                T.Expect<BusinessRuleException>("issue only once", "Only an approved refund", () => bs.IssueRefund(fx.Oper, big));
                T.Expect<BusinessRuleException>("issued refunds count against the paid amount", "exceeds the net amount paid", () => bs.RequestRefund(fx.Bill, pol, 200m, "More"));

                int small = bs.RequestRefund(fx.Bill, pol, 100m, "Goodwill");
                bs.ApproveRefund(fx.Bill, small);
                T.Equal("a small refund may be approved by the requester", Status.Approved, fx.Store.Get<Refund>(small).Status);
                bs.RejectRefund(fx.Bill2, small, "Changed our mind");
                T.Equal("approved refund can still be rejected", Status.Rejected, fx.Store.Get<Refund>(small).Status);
                T.Expect<BusinessRuleException>("reject only once", "already Rejected", () => bs.RejectRefund(fx.Bill2, small, "again"));
                T.Expect<ValidationException>("reject needs a reason", "Reason", () => bs.RejectRefund(fx.Bill2, bs.RequestRefund(fx.Bill, pol, 50m, "x"), ""));
                T.Equal("refund list by status", 1, bs.Refunds(fx.Auditor, Status.Issued).Count);
                T.Expect<AccessDeniedException>("agent cannot list refunds", () => bs.Refunds(fx.Agent, null));
            }

            using (Fx fx = new Fx())
            {
                // commissions: 15% of 673.31 = 100.9965 -> 101.00
                BillingService bs = fx.App.Billing;
                int pol = fx.BoundPolicy(1, -20);
                T.Equal("accrued commissions", 1, bs.Commissions(fx.Auditor, "AG1", Status.Accrued).Count);
                T.Expect<AccessDeniedException>("agent cannot pay commissions", () => bs.PayCommissions(fx.Agent, "AG1"));
                T.Equal("commission paid", 101.00m, bs.PayCommissions(fx.Bill, "AG1"));
                T.Equal("nothing left to pay", 0m, bs.PayCommissions(fx.Bill, "AG1"));
                T.Equal("status paid", 1, bs.Commissions(fx.Auditor, "AG1", Status.Paid).Count);

                Policy p = fx.Store.Get<Policy>(pol);
                decimal unearned = PolicyRules.ProRata(DefaultPremium, p.EffectiveDate, p.ExpirationDate, fx.Today);
                fx.App.Policies.Cancel(fx.Uw, pol, fx.Today, "Test");
                T.Equal("cancellation accrues a negative commission", -Money.Round(unearned * 0.15m), fx.Store.First<Commission>(new Query().Eq("Status", Status.Accrued)).Amount);
                T.Expect<BusinessRuleException>("a negative net is not paid", "negative", () => bs.PayCommissions(fx.Bill, "AG1"));
                T.Equal("failed payout rolled back", 1, fx.Store.Count<Commission>(new Query().Eq("Status", Status.Accrued)));
            }
        }

        private static Invoice ApplyPartial(Fx fx, int invoiceId)
        {
            fx.App.Billing.RecordPayment(fx.Bill, invoiceId, 100m, "Cash", "PART-1");
            return fx.Store.Get<Invoice>(invoiceId);
        }
    }
}
