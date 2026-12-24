// Builds the synthetic demo data set by driving the real services (so every rule, approval, ledger entry and audit
// row is produced the same way a user would produce it) with a settable clock that walks through the past year.
// Nothing here bypasses validation except the few rows no service creates: configuration, templates and the first admin.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PropertyInsurance.Core;
using PropertyInsurance.Tools;

namespace PropertyInsurance.Seed
{
    public sealed class SeedOptions
    {
        public DateTime AsOf = DateTime.Today;
        public string Password;
        public string DocumentFolder;
        public int Customers = 120;
        public int Iterations = 10000;
        public int RandomSeed = 20100715;
    }

    public sealed class SeedReport
    {
        public Dictionary<string, int> Counts = new Dictionary<string, int>();
        public List<string> Notes = new List<string>();
        public List<string> Skipped = new List<string>();
        public List<JobResult> Jobs = new List<JobResult>();
    }

    public static class DemoSeeder
    {
        /// <summary>Writes the demo marker into an empty, local, demo-named datastore. Everything else refuses to run without it.</summary>
        public static void Initialize(IStore store)
        {
            DemoGuard.RequireLocal(store);
            DemoGuard.RequireDemoName(store);
            foreach (KeyValuePair<string, int> kv in DemoGuard.RowCounts(store))
            {
                if (kv.Value > 0) throw new DemoGuardException("Refusing to initialise " + store.Describe() + ": table " + kv.Key + " already holds rows.");
            }
            DemoMarker m = new DemoMarker();
            m.Title = DemoGuard.MarkerTitle;
            m.CreatedOn = DateTime.Now;
            m.Note = "Synthetic training data only. Created by the demo setup tool.";
            store.Insert(m);
        }

        public static SeedReport Run(IStore store, SeedOptions options)
        {
            DemoGuard.RequireLocal(store);
            DemoGuard.RequireDemoName(store);
            DemoGuard.RequireMarker(store);
            DemoGuard.RequireEmptyForSeed(store);
            if (options.Customers < 100 || options.Customers > 120) throw new ArgumentException("Customers must be between 100 and 120");
            if (Text.IsBlank(options.DocumentFolder)) throw new ArgumentException("A document folder is required");
            SeedRun run = new SeedRun(store, options);
            return run.Execute();
        }
    }

    internal delegate void SeedStep();

    internal sealed class PropPlan
    {
        public Property Prop;
        public int J;
        public string Kind;
        public DateTime Eff;
        public DateTime QuoteDay;
    }

    internal sealed class SeedRun
    {
        private readonly IStore store;
        private readonly SeedOptions opt;
        private readonly Random rnd;
        private readonly FixedClock clock;
        private readonly DateTime asOf;
        private readonly DateTime cap;
        private readonly AppServices app;
        private readonly SeedReport report = new SeedReport();
        private readonly Dictionary<string, Principal> people = new Dictionary<string, Principal>();
        private Principal admin;
        private readonly List<int> claimIds = new List<int>();
        private readonly List<int> postedPayments = new List<int>();
        private string documentRoot;

        public SeedRun(IStore store, SeedOptions options)
        {
            this.store = store;
            opt = options;
            rnd = new Random(options.RandomSeed);
            asOf = options.AsOf.Date;
            cap = asOf.AddHours(17);
            clock = new FixedClock(asOf.AddDays(-430).AddHours(9));
            SecurityOptions so = new SecurityOptions();
            so.Iterations = options.Iterations;
            documentRoot = Path.GetFullPath(options.DocumentFolder).TrimEnd('\\', '/');
            app = new AppServices(store, clock, so, documentRoot);
        }

        // ---- helpers -------------------------------------------------------------------------------------

        private void At(DateTime day)
        {
            DateTime t = day.Date.AddHours(9);
            if (t > cap) t = cap;
            clock.Set(t);
        }

        private void Step(int days)
        {
            DateTime t = clock.Now.AddDays(days);
            if (t > cap) t = cap;
            clock.Set(t);
        }

        private Principal P(string login) { return people[login]; }

        private T Pick<T>(T[] pool) { return pool[rnd.Next(pool.Length)]; }

        /// <summary>Runs a step; a business-rule refusal is recorded (and later written to the error log) instead of aborting the whole seed.</summary>
        private bool Try(string what, SeedStep step)
        {
            try
            {
                step();
                return true;
            }
            catch (BusinessRuleException ex) { report.Skipped.Add(what + ": " + ex.Message); }
            catch (ValidationException ex) { report.Skipped.Add(what + ": " + ex.Message); }
            return false;
        }

        /// <summary>Deliberately attempts something a rule must refuse and records whether the refusal happened.</summary>
        private void Expect(string what, SeedStep step)
        {
            try
            {
                step();
                report.Notes.Add("UNEXPECTED: " + what + " was allowed");
            }
            catch (PropertyInsuranceException ex)
            {
                report.Notes.Add("Refused as designed (" + ex.GetType().Name + "): " + what);
            }
        }

        private static decimal Thousands(decimal value) { return Math.Round(value / 1000m) * 1000m; }

        // ---- reference data and users --------------------------------------------------------------------

        private static string DescribeSetting(string key)
        {
            switch (key)
            {
                case "BaseRatePer1000": return "Base annual premium per 1,000 of replacement value";
                case "ReferralReplacementValue": return "Replacement value above which an underwriting referral is required";
                case "ReferralRiskScore": return "Risk score at or above which an underwriting referral is required";
                case "ClaimPaymentApprovalThreshold": return "Claim payments above this amount need a claims manager";
                case "RefundApprovalThreshold": return "Refunds above this amount need a second approver";
                case "FraudReviewScore": return "Fraud score at or above which a claim goes to fraud review";
                case "RenewalLeadDays": return "Days before expiry that the renewal job quotes a renewal";
                case "InvoiceGraceDays": return "Days after the due date before an invoice is overdue";
                case "DefaultInitialReserve": return "Initial indemnity reserve set at first notice of loss";
                case "MinimumOpenReserve": return "Open claims are topped up to at least this reserve";
                case "AgentCommissionRate": return "Agent commission as a fraction of written premium";
                case "SearchResultLimit": return "Maximum rows returned by a search";
                case "ReportRowLimit": return "Maximum rows in a report or export";
                case "ReinstatementWindowDays": return "Days after cancellation in which a policy can be reinstated";
                case "DocumentMaxBytes": return "Largest accepted document upload in bytes";
                default: return "User that receives overdue-invoice diary tasks";
            }
        }

        private void SeedConfiguration()
        {
            foreach (KeyValuePair<string, string> kv in Settings.Defaults)
            {
                ConfigSetting c = new ConfigSetting();
                c.Key = kv.Key;
                c.Value = kv.Value;
                c.Description = DescribeSetting(kv.Key);
                store.Insert(c);
            }
            string[][] lookups = new string[][]
            {
                new string[] { "LossType", "Fire", "Fire" }, new string[] { "LossType", "Water", "Water damage" },
                new string[] { "LossType", "Wind", "Wind" }, new string[] { "LossType", "Hail", "Hail" },
                new string[] { "LossType", "Theft", "Theft" }, new string[] { "LossType", "Liability", "Liability" },
                new string[] { "LossType", "Other", "Other" },
                new string[] { "Product", "HO3", "Homeowners (HO-3)" }, new string[] { "Product", "HO6", "Condominium (HO-6)" },
                new string[] { "Product", "DP3", "Dwelling fire (DP-3)" },
                new string[] { "PayMethod", "Check", "Check" }, new string[] { "PayMethod", "ACH", "ACH transfer" },
                new string[] { "PayMethod", "Card", "Card" }, new string[] { "PayMethod", "Cash", "Cash" },
                new string[] { "Construction", "Frame", "Wood frame" }, new string[] { "Construction", "Masonry", "Masonry" },
                new string[] { "Construction", "Superior", "Superior (fire resistive)" }
            };
            foreach (string[] l in lookups) app.Admin.SaveLookup(admin, l[0], l[1], l[2], true);

            AddFactors("Construction", new string[] { "Frame", "Masonry", "Superior" }, new decimal[] { 1.15m, 1.00m, 0.85m });
            AddFactors("Protection", new string[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" },
                new decimal[] { 0.80m, 0.85m, 0.90m, 0.95m, 1.00m, 1.05m, 1.12m, 1.20m, 1.30m, 1.40m });
            AddFactors("Sprinkler", new string[] { "Yes", "No" }, new decimal[] { 0.90m, 1.00m });
            AddFactors("Flood", new string[] { "X", "B", "A", "AE", "V" }, new decimal[] { 1.00m, 1.05m, 1.25m, 1.45m, 1.80m });
            AddFactors("Roof", new string[] { "Asphalt", "Metal", "Tile", "Slate" }, new decimal[] { 1.05m, 0.90m, 0.95m, 0.92m });
            AddFactors("Deductible", new string[] { "500", "1000", "2500", "5000" }, new decimal[] { 1.12m, 1.00m, 0.90m, 0.80m });

            Moratorium m = new Moratorium();
            m.Name = "Louisiana new-business pause (synthetic)";
            m.State = "LA";
            m.PostalPrefix = string.Empty;
            m.StartDate = asOf.AddDays(-60);
            m.EndDate = asOf.AddDays(300);
            m.Reason = "Synthetic catastrophe-accumulation limit; renewals are still accepted";
            m.Active = true;
            app.Underwriting.AddMoratorium(admin, m);
            Moratorium old = new Moratorium();
            old.Name = "Eastern Texas hail pause (ended)";
            old.State = "TX";
            old.PostalPrefix = "750";
            old.StartDate = asOf.AddDays(-250);
            old.EndDate = asOf.AddDays(-100);
            old.Reason = "Synthetic hail season pause that has ended";
            old.Active = true;
            app.Underwriting.AddMoratorium(admin, old);

            AddTemplate("WELCOME", "Welcome letter", "Welcome - policy {PolicyNo}",
                "Dear {CustomerName},\r\n\r\nThank you for choosing us. Policy {PolicyNo} has an annual premium of {Premium} and runs until {ExpirationDate}.\r\n\r\nSincerely,\r\n{Sender}\r\n{Today}\r\n\r\n(Synthetic training letter.)");
            AddTemplate("RENEWAL", "Renewal notice", "Your policy {PolicyNo} renews on {ExpirationDate}",
                "Dear {CustomerName},\r\n\r\nPolicy {PolicyNo} expires on {ExpirationDate}. The current annual premium is {Premium}; a renewal offer follows.\r\n\r\n{Sender}\r\n{Today}\r\n\r\n(Synthetic training letter.)");
            AddTemplate("CANCEL", "Cancellation notice", "Cancellation of policy {PolicyNo}",
                "Dear {CustomerName},\r\n\r\nPolicy {PolicyNo} has been cancelled. Any unearned premium will be refunded after approval.\r\n\r\n{Sender}\r\n{Today}\r\n\r\n(Synthetic training letter.)");
            AddTemplate("OVERDUE", "Overdue premium reminder", "Premium reminder for policy {PolicyNo}",
                "Dear {CustomerName},\r\n\r\nAn instalment on policy {PolicyNo} is overdue. Please pay as soon as possible to avoid cancellation.\r\n\r\n{Sender}\r\n{Today}\r\n\r\n(Synthetic training letter.)");
            AddTemplate("CLAIMACK", "Claim acknowledgement", "We received claim {ClaimNo}",
                "Dear {CustomerName},\r\n\r\nWe received claim {ClaimNo} under policy {PolicyNo}. An adjuster will contact you shortly.\r\n\r\n{Sender}\r\n{Today}\r\n\r\n(Synthetic training letter.)");
        }

        private void AddFactors(string category, string[] keys, decimal[] factors)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                RatingFactor f = new RatingFactor();
                f.Category = category;
                f.FactorKey = keys[i];
                f.Factor = factors[i];
                f.Active = true;
                app.Underwriting.SaveRatingFactor(admin, f);
            }
        }

        private void AddTemplate(string code, string name, string subject, string body)
        {
            Template t = new Template();
            t.Code = code;
            t.Name = name;
            t.Subject = subject;
            t.Body = body;
            t.Active = true;
            store.Insert(t);
        }

        private void SeedUsers()
        {
            List<string> problems = new List<string>(PasswordHasher.PolicyErrors(opt.Password, "admin1", app.SecurityOptions.MinPasswordLength));
            if (problems.Count > 0) throw new ValidationException(problems);
            AppUser u = new AppUser();
            u.LoginName = "admin1";
            u.DisplayName = "Demo Administrator";
            u.Email = "admin1@example.test";
            u.Active = true;
            u.CreatedOn = clock.Now;
            int id = store.Insert(u);
            Credential c = new Credential();
            c.UserId = id;
            c.Salt = PasswordHasher.NewSalt();
            c.Hash = PasswordHasher.Derive(opt.Password, c.Salt, opt.Iterations);
            c.Iterations = opt.Iterations;
            c.FailedCount = 0;
            c.MustChange = false;
            c.ChangedOn = clock.Now;
            store.Insert(c);
            UserRole r = new UserRole();
            r.UserId = id;
            r.Role = Roles.Admin;
            store.Insert(r);
            admin = Make(id, "admin1", "Demo Administrator", new string[] { Roles.Admin });
            people["admin1"] = admin;

            AddUser(BatchRunner.SystemLogin, "Batch Operator (service account)", Roles.Operator);
            AddUser("oper1", "Olivia Operator", Roles.Operator);
            AddUser("uw1", "Ursula Underwood", Roles.Underwriter);
            AddUser("uw2", "Victor Underhill", Roles.Underwriter);
            AddUser("adj1", "Adrian Adjuster", Roles.Adjuster);
            AddUser("adj2", "Amelia Adjuster", Roles.Adjuster);
            AddUser("cm1", "Carla Claimsmanager", Roles.ClaimsManager, Roles.Adjuster);
            AddUser("agent1", "Aaron Agent", Roles.Agent);
            AddUser("agent2", "Agnes Agent", Roles.Agent);
            AddUser("billing1", "Bianca Billing", Roles.Billing);
            AddUser("billing2", "Bruno Billing", Roles.Billing);
            AddUser("reins1", "Renata Reinsurance", Roles.Reinsurance);
            AddUser("auditor1", "Augustin Auditor", Roles.Auditor);
        }

        private void AddUser(string login, string display, params string[] roles)
        {
            int id = app.Auth.CreateUser(admin, login, display, login + "@example.test", opt.Password, roles);
            people[login] = Make(id, login, display, roles);
        }

        private static Principal Make(int id, string login, string display, string[] roles)
        {
            Principal p = new Principal();
            p.UserId = id;
            p.LoginName = login;
            p.DisplayName = display;
            foreach (string r in roles) p.Roles.Add(r);
            return p;
        }

        private void SeedTreaties()
        {
            Treaty qs = new Treaty();
            qs.TreatyNo = "QS-2026-01";
            qs.Name = "Property quota share (synthetic)";
            qs.Reinsurer = SeedData.Parties[0];
            qs.CededShare = 0.25m;
            qs.RetentionLimit = 0m;
            qs.TreatyLimit = 50000000m;
            qs.EffectiveFrom = asOf.AddYears(-3);
            qs.EffectiveTo = asOf.AddYears(1);
            qs.Active = true;
            app.Reinsurance.SaveTreaty(P("reins1"), qs);
            Treaty sp = new Treaty();
            sp.TreatyNo = "SP-2026-02";
            sp.Name = "High-value surplus (synthetic)";
            sp.Reinsurer = SeedData.Parties[1];
            sp.CededShare = 0.40m;
            sp.RetentionLimit = 500000m;
            sp.TreatyLimit = 20000000m;
            sp.EffectiveFrom = asOf.AddYears(-3);
            sp.EffectiveTo = asOf.AddYears(1);
            sp.Active = true;
            app.Reinsurance.SaveTreaty(P("reins1"), sp);
            Treaty old = new Treaty();
            old.TreatyNo = "XL-2022-03";
            old.Name = "Catastrophe excess of loss, expired (synthetic)";
            old.Reinsurer = SeedData.Parties[2];
            old.CededShare = 0.10m;
            old.RetentionLimit = 1000000m;
            old.TreatyLimit = 10000000m;
            old.EffectiveFrom = asOf.AddYears(-6);
            old.EffectiveTo = asOf.AddYears(-4);
            old.Active = false;
            app.Reinsurance.SaveTreaty(P("reins1"), old);
        }

        // ---- customers and properties --------------------------------------------------------------------

        private readonly List<int> propertyIds = new List<int>();

        private Customer NewCustomer(int i, Place place, string first, string last)
        {
            Customer c = new Customer();
            c.FirstName = first;
            c.LastName = last;
            c.Email = (first + "." + last + i.ToString(CultureInfo.InvariantCulture)).ToLowerInvariant() + "@example.test";
            c.Phone = "555-01" + (i % 100).ToString("00", CultureInfo.InvariantCulture);
            c.Street = rnd.Next(100, 9900).ToString(CultureInfo.InvariantCulture) + " " + Pick(SeedData.StreetNames);
            c.City = place.City;
            c.State = place.State;
            c.Postal = (place.PostalBase + rnd.Next(0, 100)).ToString("00000", CultureInfo.InvariantCulture);
            c.DateOfBirth = asOf.AddYears(-rnd.Next(25, 86)).AddDays(-rnd.Next(0, 360));
            return c;
        }

        private Property NewProperty(int customerId, string street, string city, string state, string postal, decimal rv)
        {
            Property p = new Property();
            p.CustomerId = customerId;
            p.Street = street;
            p.City = city;
            p.State = state;
            p.Postal = postal;
            p.YearBuilt = rnd.Next(1948, asOf.Year - 2);
            p.SquareFeet = rnd.Next(900, 4500);
            p.Construction = Pick(SeedData.Construction);
            p.Roof = Pick(SeedData.Roof);
            p.Stories = rnd.Next(1, 4);
            p.ProtectionClass = rnd.Next(1, 11);
            p.HasSprinkler = rnd.Next(100) < 15;
            p.FloodZone = Pick(SeedData.FloodZones);
            p.ReplacementValue = rv > 0m ? rv : Thousands(p.SquareFeet * rnd.Next(110, 210));
            return p;
        }

        private void SeedCustomers()
        {
            At(asOf.AddDays(-420));
            Principal agent = P("agent1");
            for (int i = 0; i < opt.Customers; i++)
            {
                Place place = SeedData.Places[i % SeedData.Places.Length];
                string first = SeedData.FirstNames[i % 30];
                string last = SeedData.LastNames[(i % 30 + 10 * (i / 30)) % 40];
                Customer c = NewCustomer(i, place, first, last);
                int cid = 0;
                if (!Try("Customer " + first + " " + last, delegate { cid = app.Customers.Create(agent, c); })) continue;
                Property home = NewProperty(cid, c.Street, c.City, c.State, c.Postal, i % 11 == 1 || i % 14 == 1 ? 1100000m + 100000m * (i % 5) : 0m);
                int pid = 0;
                if (Try("Property for " + c.LastName, delegate { pid = app.Customers.AddProperty(agent, home); })) propertyIds.Add(pid);
                if (i % 9 == 0)
                {
                    Property second = NewProperty(cid, rnd.Next(100, 9900).ToString(CultureInfo.InvariantCulture) + " Lakeview Rd", c.City, c.State, c.Postal, 0m);
                    int pid2 = 0;
                    if (Try("Second property for " + c.LastName, delegate { pid2 = app.Customers.AddProperty(agent, second); })) propertyIds.Add(pid2);
                }
            }
            // One customer in the moratorium state: their quote is refused, which shows the rule working.
            Customer bayou = NewCustomer(900, new Place("Bayou Landing", "LA", 70500), "Lena", "Thibodeaux");
            int bid = app.Customers.Create(agent, bayou);
            Property bp = NewProperty(bid, bayou.Street, bayou.City, bayou.State, bayou.Postal, 0m);
            int bpid = app.Customers.AddProperty(agent, bp);
            At(asOf);
            QuoteRequest q = new QuoteRequest();
            q.CustomerId = bid;
            q.PropertyId = bpid;
            q.Product = "HO3";
            q.EffectiveDate = asOf.AddDays(10);
            q.Deductible = 1000m;
            q.AgentCode = "AG001";
            Expect("new-business quote in a moratorium state (LA)", delegate { app.Policies.Quote(agent, q); });
        }

        // ---- policies ------------------------------------------------------------------------------------

        private void ResolveReferral(int policyId, int j, bool approve)
        {
            Referral r = store.First<Referral>(new Query().Eq("PolicyId", policyId).Eq("Status", Status.Pending));
            if (r == null) return;
            Principal uw = (j % 2 == 0) ? P("uw1") : P("uw2");
            Step(1);
            Try("Referral decision for policy " + policyId, delegate
            {
                app.Underwriting.Decide(uw, r.Id, approve, approve ? "Approved after desktop survey (synthetic)" : "Declined: construction and flood exposure outside appetite (synthetic)");
            });
        }

        private int QuoteAndBind(Property prop, DateTime eff, DateTime quoteDay, int j, string mode)
        {
            Principal agent = (j % 2 == 0) ? P("agent1") : P("agent2");
            QuoteRequest q = new QuoteRequest();
            q.CustomerId = prop.CustomerId;
            q.PropertyId = prop.Id;
            q.Product = Pick(SeedData.Products);
            q.EffectiveDate = eff;
            q.Deductible = Pick(SeedData.Deductibles);
            q.AgentCode = (j % 2 == 0) ? "AG001" : "AG002";
            At(quoteDay);
            int pid = 0;
            if (!Try("Quote " + prop.PropertyNo, delegate { pid = app.Policies.Quote(agent, q); })) return 0;
            Policy p = store.Require<Policy>(pid);
            if (p.Status == Status.Referred)
            {
                if (mode == "pending") return pid;
                ResolveReferral(pid, j, mode != "decline");
                if (store.Require<Policy>(pid).Status != Status.Quoted) return pid;
            }
            if (mode == "quoteonly") return pid;
            At(eff);
            int installments = Pick(SeedData.InstallmentChoices);
            Try("Bind " + p.PolicyNo, delegate { app.Policies.Bind(agent, pid, installments); });
            return pid;
        }

        private void SeedPolicies()
        {
            List<PropPlan> plans = new List<PropPlan>();
            for (int j = 0; j < propertyIds.Count; j++)
            {
                Property prop = store.Require<Property>(propertyIds[j]);
                if (prop.State == "LA") continue;
                PropPlan plan = new PropPlan();
                plan.Prop = prop;
                plan.J = j;
                bool highValue = prop.ReplacementValue > 1000000m;
                if (highValue)
                {
                    plan.Kind = "highvalue";
                    plan.Eff = asOf.AddDays(-rnd.Next(10, 200));
                }
                else if (j % 11 == 5 && j % 3 != 0)
                {
                    plan.Kind = "quoteonly";
                    plan.Eff = asOf.AddDays(rnd.Next(5, 41));
                }
                else if (j % 3 == 0)
                {
                    plan.Kind = "renewed";
                    plan.Eff = asOf.AddDays(-365 - 20 - (j % 35));
                }
                else
                {
                    plan.Kind = "normal";
                    plan.Eff = asOf.AddDays(-rnd.Next(0, 331));
                }
                plan.QuoteDay = plan.Kind == "quoteonly" ? asOf : plan.Eff.AddDays(-rnd.Next(0, 8));
                plans.Add(plan);
            }
            plans.Sort(delegate(PropPlan a, PropPlan b) { return a.QuoteDay.CompareTo(b.QuoteDay); });

            int highSeen = 0;
            foreach (PropPlan plan in plans)
            {
                if (plan.Kind == "quoteonly")
                {
                    QuoteAndBind(plan.Prop, plan.Eff, plan.QuoteDay, plan.J, "quoteonly");
                }
                else if (plan.Kind == "highvalue")
                {
                    // 1st and 2nd high-value quotes are approved, the 3rd is declined, the rest stay in the referral queue.
                    string mode = highSeen < 2 ? "bind" : (highSeen == 2 ? "decline" : "pending");
                    highSeen++;
                    QuoteAndBind(plan.Prop, plan.Eff, plan.QuoteDay, plan.J, mode);
                }
                else if (plan.Kind == "renewed")
                {
                    RenewedChain(plan);
                }
                else
                {
                    // A few ordinary quotes whose risk score triggers a referral are approved; one in six is declined.
                    QuoteAndBind(plan.Prop, plan.Eff, plan.QuoteDay, plan.J, plan.J % 6 == 1 ? "decline" : "bind");
                }
            }
        }

        private void RenewedChain(PropPlan plan)
        {
            int first = QuoteAndBind(plan.Prop, plan.Eff, plan.QuoteDay, plan.J, "bind");
            if (first == 0 || store.Require<Policy>(first).Status != Status.InForce) return;
            Principal agent = (plan.J % 2 == 0) ? P("agent1") : P("agent2");
            DateTime exp = plan.Eff.AddYears(1);
            At(exp.AddDays(-40));
            int renewal = 0;
            if (!Try("Renew policy " + first, delegate { renewal = app.Policies.Renew(agent, first); })) return;
            if (store.Require<Policy>(renewal).Status == Status.Referred) ResolveReferral(renewal, plan.J, true);
            if (store.Require<Policy>(renewal).Status != Status.Quoted) return;
            At(exp);
            int installments = Pick(SeedData.InstallmentChoices);
            Try("Bind renewal " + renewal, delegate { app.Policies.Bind(agent, renewal, installments); });
        }

        private void PolicyChanges()
        {
            Principal uw = P("uw1");
            string[] reasons = new string[] { "Insured request", "Property sold", "Non-payment of premium", "Moved to another carrier" };
            int k = 0;
            foreach (Policy p in store.Find<Policy>(new Query().Eq("Status", Status.InForce).Asc("Id")))
            {
                bool plain = p.RenewalOfId == 0 && p.EffectiveDate <= asOf.AddDays(-90) && p.ExpirationDate > asOf.AddDays(5)
                    && !store.Exists<Policy>(new Query().Eq("RenewalOfId", p.Id));
                if (!plain) continue;
                k++;
                int pid = p.Id;
                if (k % 7 == 0 || k % 7 == 3)
                {
                    Property prop = store.Require<Property>(p.PropertyId);
                    decimal newValue = Thousands(prop.ReplacementValue * (k % 7 == 0 ? 1.12m : 0.92m));
                    decimal newDeductible = p.Deductible == 1000m ? 2500m : 1000m;
                    At(p.EffectiveDate.AddDays(45));
                    DateTime effective = clock.Today;
                    Try("Endorse " + p.PolicyNo, delegate { app.Policies.Endorse(uw, pid, newValue, newDeductible, effective, "Replacement value and deductible updated after review"); });
                }
                else if (k % 13 == 2)
                {
                    DateTime cancelDate = p.EffectiveDate.AddDays(rnd.Next(30, 76));
                    At(cancelDate);
                    string reason = reasons[k % reasons.Length];
                    if (!Try("Cancel " + p.PolicyNo, delegate { app.Policies.Cancel(uw, pid, cancelDate, reason); })) continue;
                    if (k % 26 == 2)
                    {
                        At(cancelDate.AddDays(10));
                        Try("Reinstate " + p.PolicyNo, delegate { app.Policies.Reinstate(uw, pid, "Payment received; reinstated within the window"); });
                    }
                }
            }
        }

        // ---- claims --------------------------------------------------------------------------------------

        private void SeedClaims()
        {
            Principal agent = P("agent1");
            Principal cm = P("cm1");
            List<Policy> bound = new List<Policy>();
            foreach (Policy p in store.Find<Policy>(new Query().Asc("Id")))
            {
                if (p.BoundOn.HasValue && p.EffectiveDate <= asOf.AddDays(-20)) bound.Add(p);
            }
            foreach (Policy p in bound)
            {
                if (rnd.Next(100) >= 50) continue;
                DateTime lo = p.EffectiveDate.AddDays(2);
                DateTime hi = asOf.AddDays(-1);
                if (p.ExpirationDate.AddDays(-1) < hi) hi = p.ExpirationDate.AddDays(-1);
                if (p.CancelDate.HasValue && p.CancelDate.Value.Date < hi) hi = p.CancelDate.Value.Date;
                if (hi < lo) continue;
                DateTime loss = lo.AddDays(rnd.Next(0, (hi - lo).Days + 1));
                FnolRequest f = new FnolRequest();
                f.PolicyId = p.Id;
                f.LossDate = loss;
                f.LossType = Pick(SeedData.LossTypes);
                f.Description = SeedData.LossDescription(f.LossType, rnd);
                At(loss.AddDays(rnd.Next(1, 7)));
                int id = 0;
                if (!Try("FNOL for " + p.PolicyNo, delegate { id = app.Claims.ReportLoss(agent, f); })) continue;
                claimIds.Add(id);
                ClaimFlow(id, claimIds.Count - 1, p);
            }
            FraudScenarios();
            Principal unauthorised = P("agent1");
            if (claimIds.Count > 0)
            {
                int target = claimIds[0];
                Expect("an agent changing a claim reserve", delegate { app.Claims.ChangeReserve(unauthorised, target, "Indemnity", 100m, "not allowed"); });
            }
            report.Notes.Add("Claims created through FNOL: " + claimIds.Count);
        }

        private decimal Raise(Principal adj, int claimId, decimal extra)
        {
            if (!Try("Raise reserve " + claimId, delegate { app.Claims.ChangeReserve(adj, claimId, "Indemnity", extra, "Reserve raised after inspection"); })) return 0m;
            return extra;
        }

        private int RequestPay(Principal adj, int claimId, string payee, decimal amount)
        {
            int pid = 0;
            Try("Request payment on claim " + claimId, delegate { pid = app.Claims.RequestPayment(adj, claimId, payee, "Indemnity", amount); });
            return pid;
        }

        private bool ApproveAndIssue(int paymentId, decimal amount, Principal other, Principal cm, Principal adj, bool issue)
        {
            Principal approver = amount > 5000m ? cm : other;
            Step(1);
            if (!Try("Approve payment " + paymentId, delegate { app.Claims.ApprovePayment(approver, paymentId); })) return false;
            if (!issue) return true;
            Step(1);
            return Try("Issue payment " + paymentId, delegate { app.Claims.IssuePayment(adj, paymentId); });
        }

        private void ClaimFlow(int id, int k, Policy policy)
        {
            Principal adj = (k % 2 == 0) ? P("adj1") : P("adj2");
            Principal other = (k % 2 == 0) ? P("adj2") : P("adj1");
            Principal cm = P("cm1");
            string payee = store.Require<Customer>(policy.CustomerId).FullName;
            Step(1);
            Try("Assign claim " + id, delegate { app.Claims.Assign(cm, id, adj.LoginName); });
            Step(1);
            if (k % 3 != 2) Try("Note on claim " + id, delegate { app.Claims.AddNote(adj, id, "Contacted the insured by phone; inspection scheduled (synthetic)."); });
            decimal extra = Money.Round(rnd.Next(1500, 8000) + rnd.Next(0, 100) / 100m);
            switch (k % 10)
            {
                case 0:
                case 1:
                case 2:
                case 9:
                    {
                        if (k % 2 == 0) Try("Investigate " + id, delegate { app.Claims.Investigate(adj, id); });
                        Step(2);
                        if (Raise(adj, id, extra) == 0m) break;
                        decimal amount = Money.Round(extra + 1000m);
                        int pay = RequestPay(adj, id, payee, amount);
                        if (pay == 0 || !ApproveAndIssue(pay, amount, other, cm, adj, true)) break;
                        Step(3);
                        if (!Try("Settle " + id, delegate { app.Claims.Settle(adj, id, "Settled at the agreed amount (synthetic)"); })) break;
                        Step(2);
                        if (!Try("Close " + id, delegate { app.Claims.Close(adj, id, "Paid in full; file closed"); })) break;
                        if (k % 10 == 1) Recover(adj, id, "Subrogation", Pick(SeedData.Parties), Money.Round(amount * 0.5m), 0.6m);
                        if (k % 10 == 2) Recover(adj, id, "Salvage", "Salvage buyer (synthetic)", Money.Round(amount * 0.2m), 1.0m);
                        if (k % 10 == 9)
                        {
                            Step(10);
                            Try("Reopen " + id, delegate { app.Claims.Reopen(cm, id, "New damage discovered by the insured (synthetic)"); });
                            Step(1);
                            Try("Investigate reopened " + id, delegate { app.Claims.Investigate(adj, id); });
                        }
                        break;
                    }
                case 3:
                    {
                        Try("Investigate " + id, delegate { app.Claims.Investigate(adj, id); });
                        Step(2);
                        if (Raise(adj, id, extra) == 0m) break;
                        decimal amount = Money.Round(extra + 1000m);
                        int pay = RequestPay(adj, id, payee, amount);
                        if (pay == 0 || !ApproveAndIssue(pay, amount, other, cm, adj, true)) break;
                        Step(2);
                        Try("Settle " + id, delegate { app.Claims.Settle(adj, id, "Settled; awaiting final paperwork (synthetic)"); });
                        break;
                    }
                case 4:
                    {
                        decimal small = Money.Round(rnd.Next(300, 1200));
                        if (Raise(adj, id, small) == 0m) break;
                        decimal amount = Money.Round(small + 500m);
                        int pay = RequestPay(adj, id, payee, amount);
                        if (pay != 0) ApproveAndIssue(pay, amount, other, cm, adj, true);
                        break;
                    }
                case 5:
                    {
                        Try("Investigate " + id, delegate { app.Claims.Investigate(adj, id); });
                        if (Raise(adj, id, extra) == 0m) break;
                        RequestPay(adj, id, payee, Money.Round(extra + 500m));
                        break;
                    }
                case 6:
                    {
                        if (Raise(adj, id, extra) == 0m) break;
                        decimal amount = Money.Round(extra + 500m);
                        int pay = RequestPay(adj, id, payee, amount);
                        if (pay != 0) ApproveAndIssue(pay, amount, other, cm, adj, false);
                        break;
                    }
                case 7:
                    {
                        if (k % 20 == 7)
                        {
                            Try("Lower reserve " + id, delegate { app.Claims.ChangeReserve(adj, id, "Indemnity", -1700m, "Reserve lowered after first inspection"); });
                        }
                        break;
                    }
                default:
                    {
                        Step(3);
                        if (Try("Deny " + id, delegate { app.Claims.Deny(cm, id, "Loss is excluded under the policy wording (synthetic)"); }) && k % 20 == 8)
                        {
                            Step(2);
                            Try("Close denied " + id, delegate { app.Claims.Close(adj, id, "Denial letter sent; file closed"); });
                        }
                        break;
                    }
            }
        }

        private void Recover(Principal adj, int claimId, string kind, string party, decimal expected, decimal fraction)
        {
            int rid = 0;
            Step(5);
            if (!Try("Open recovery " + claimId, delegate { rid = app.Claims.OpenRecovery(adj, claimId, kind, party, expected); })) return;
            decimal amount = Money.Round(expected * fraction);
            Step(20);
            Try("Record recovery " + rid, delegate { app.Claims.RecordRecovery(adj, rid, amount); });
        }

        private readonly List<int> fraudClaimIds = new List<int>();

        /// <summary>Three claims that look innocent at first notice but gain a large reserve; the fraud batch job later flags them.</summary>
        private void FraudScenarios()
        {
            Principal agent = P("agent1");
            Principal cm = P("cm1");
            foreach (Policy p in store.Find<Policy>(new Query().Eq("Status", Status.InForce).Asc("Id")))
            {
                if (fraudClaimIds.Count >= 3) break;
                if (p.EffectiveDate > asOf.AddDays(-90) || p.ExpirationDate <= asOf) continue;
                if (store.Exists<Claim>(new Query().Eq("PolicyId", p.Id))) continue;
                DateTime loss = p.EffectiveDate.AddDays(3);
                while (loss.DayOfWeek != DayOfWeek.Saturday) loss = loss.AddDays(1);
                FnolRequest f = new FnolRequest();
                f.PolicyId = p.Id;
                f.LossDate = loss;
                f.LossType = "Theft";
                f.Description = SeedData.LossDescription("Theft", rnd);
                At(loss.AddDays(36));
                int id = 0;
                if (!Try("Fraud-scenario FNOL " + p.PolicyNo, delegate { id = app.Claims.ReportLoss(agent, f); })) continue;
                Property prop = store.Require<Property>(p.PropertyId);
                Claim c = store.Require<Claim>(id);
                decimal raise = Money.Round(prop.ReplacementValue * 0.5m + 1000m - c.TotalReserve);
                if (raise > 0m) Try("Raise reserve " + id, delegate { app.Claims.ChangeReserve(cm, id, "Indemnity", raise, "Reserve raised pending investigation (synthetic)"); });
                Try("Assign " + id, delegate { app.Claims.Assign(cm, id, "adj1"); });
                fraudClaimIds.Add(id);
                claimIds.Add(id);
            }
        }

        // ---- billing -------------------------------------------------------------------------------------

        private void SeedBilling()
        {
            Principal b1 = P("billing1");
            Principal b2 = P("billing2");
            int n = 0;
            foreach (Invoice inv in store.Find<Invoice>(new Query().Asc("Id")))
            {
                decimal open = inv.Amount - inv.PaidAmount;
                if (inv.Status == Status.Void || open <= 0m || inv.DueDate > asOf.AddDays(14)) continue;
                n++;
                int roll = rnd.Next(100);
                if (roll >= 88) continue;
                decimal amount = roll < 80 ? open : Money.Round(open / 2m);
                DateTime day = inv.DueDate.AddDays(-rnd.Next(0, 4));
                if (day < inv.IssuedOn.Date) day = inv.IssuedOn.Date;
                At(day);
                int invoiceId = inv.Id;
                string method = Pick(SeedData.PayMethods);
                string reference = "SYN-" + n.ToString("00000", CultureInfo.InvariantCulture);
                int payId = 0;
                if (Try("Pay invoice " + inv.InvoiceNo, delegate { payId = app.Billing.RecordPayment(b1, invoiceId, amount, method, reference); })) postedPayments.Add(payId);
            }
            At(asOf);
            for (int i = 0; i < 4 && i * 9 < postedPayments.Count; i++)
            {
                int payId = postedPayments[i * 9];
                Try("Reverse payment " + payId, delegate { app.Billing.ReversePayment(b1, payId, "Returned item (synthetic NSF)"); });
            }
            ManualRefunds(b1, b2);
            ProcessCancelRefunds(b1, b2);
            At(asOf);
            Try("Pay commissions AG001", delegate { app.Billing.PayCommissions(b1, "AG001"); });
        }

        private void ManualRefunds(Principal b1, Principal b2)
        {
            int made = 0;
            foreach (Policy p in store.Find<Policy>(new Query().Eq("Status", Status.InForce).Asc("Id")))
            {
                if (made >= 8) break;
                decimal paid = store.Sum<Invoice>("PaidAmount", new Query().Eq("PolicyId", p.Id));
                decimal refunded = store.Sum<Refund>("Amount", new Query().Eq("PolicyId", p.Id).In("Status", new object[] { Status.Requested, Status.Approved, Status.Issued }));
                decimal available = paid - refunded;
                if (available < 300m) continue;
                bool large = made == 0 && available > 1500m;
                decimal amount = large ? 1200m : Money.Round(Math.Min(available * 0.1m, 400m));
                if (amount <= 0m) continue;
                int polId = p.Id;
                int rid = 0;
                At(asOf.AddDays(-rnd.Next(1, 20)));
                if (!Try("Refund request " + p.PolicyNo, delegate { rid = app.Billing.RequestRefund(b1, polId, amount, "Overpayment returned to the insured (synthetic)"); })) continue;
                made++;
                if (large)
                {
                    Expect("the requester approving their own refund above the threshold", delegate { app.Billing.ApproveRefund(b1, rid); });
                }
                if (made % 4 == 0)
                {
                    Try("Reject refund " + rid, delegate { app.Billing.RejectRefund(b2, rid, "Amount does not match the payment record"); });
                    continue;
                }
                if (made % 4 == 3) continue;
                Try("Approve refund " + rid, delegate { app.Billing.ApproveRefund(b2, rid); });
                if (made % 4 == 1) Try("Issue refund " + rid, delegate { app.Billing.IssueRefund(b1, rid); });
            }
        }

        private void ProcessCancelRefunds(Principal b1, Principal b2)
        {
            int m = 0;
            foreach (Refund r in store.Find<Refund>(new Query().Eq("Status", Status.Requested).Asc("Id")))
            {
                if (r.Reason == null || r.Reason.IndexOf("Overpayment", StringComparison.Ordinal) >= 0) continue;
                int rid = r.Id;
                m++;
                At(asOf.AddDays(-rnd.Next(1, 15)));
                if (m % 3 == 2) continue;
                Try("Approve cancel refund " + rid, delegate { app.Billing.ApproveRefund(b2, rid); });
                if (m % 3 == 0) Try("Issue cancel refund " + rid, delegate { app.Billing.IssueRefund(b1, rid); });
            }
        }

        // ---- documents, correspondence, tasks ------------------------------------------------------------

        private void SeedWorkflow()
        {
            List<Customer> customers = store.Find<Customer>(new Query().Asc("Id"));
            List<Policy> policies = store.Find<Policy>(new Query().Asc("Id"));
            string[] categories = new string[] { "Inspection", "Photo list", "Proof of loss", "Correspondence", "ID check" };
            for (int k = 0; k < 45; k++)
            {
                string type;
                int entityId;
                Principal uploader;
                if (k % 3 == 2 && claimIds.Count > 0)
                {
                    type = "Claim";
                    entityId = claimIds[k % claimIds.Count];
                    uploader = P("adj1");
                }
                else if (k % 3 == 1 && policies.Count > 0)
                {
                    type = "Policy";
                    entityId = policies[(k * 7) % policies.Count].Id;
                    uploader = P("agent2");
                }
                else
                {
                    type = "Customer";
                    entityId = customers[(k * 5) % customers.Count].Id;
                    uploader = P("agent1");
                }
                At(asOf.AddDays(-rnd.Next(0, 60)));
                string name = "note-" + k.ToString("000", CultureInfo.InvariantCulture) + ".txt";
                byte[] data = Encoding.ASCII.GetBytes("Synthetic " + type + " document " + k + ". No real person or property is described.\r\n");
                string cat = categories[k % categories.Length];
                Try("Upload " + name, delegate { app.Documents.Upload(uploader, type, entityId, name, "text/plain", data, cat); });
            }
            Expect("uploading an executable file", delegate { app.Documents.Upload(P("agent1"), "Customer", customers[0].Id, "setup.exe", "application/octet-stream", new byte[] { 1, 2, 3 }, "Other"); });

            At(asOf);
            for (int k = 0; k < 40; k++)
            {
                Policy p = policies[(k * 3) % policies.Count];
                if (!p.BoundOn.HasValue) continue;
                int pid = p.Id;
                string code = (k % 3 == 0) ? "WELCOME" : (k % 3 == 1 ? "RENEWAL" : "CANCEL");
                if (code == "CANCEL" && p.Status != Status.Cancelled) code = "WELCOME";
                string template = code;
                Try("Letter " + template, delegate { app.Correspondence.Generate(P("agent1"), template, "Policy", pid); });
            }
            for (int k = 0; k < 12 && k < claimIds.Count; k++)
            {
                int cid = claimIds[k];
                Try("Claim letter", delegate { app.Correspondence.Generate(P("adj2"), "CLAIMACK", "Claim", cid); });
            }
            int overdue = 0;
            foreach (Invoice inv in store.Find<Invoice>(new Query().Asc("Id")))
            {
                if (overdue >= 6) break;
                if (inv.Status == Status.Void || inv.Amount - inv.PaidAmount <= 0m || inv.DueDate.AddDays(15) >= asOf) continue;
                int pid = inv.PolicyId;
                overdue++;
                Try("Overdue letter", delegate { app.Correspondence.Generate(P("billing1"), "OVERDUE", "Policy", pid); });
            }

            string[] assignees = new string[] { "agent1", "agent2", "uw1", "uw2", "adj1", "adj2", "cm1", "billing1", "billing2", "reins1" };
            string[] titles = new string[]
            {
                "Follow up on inspection report", "Call insured about missing documents", "Review referral backlog", "Confirm roof replacement date",
                "Check flood certificate", "Send renewal offer", "Reconcile instalment payments", "Review reserve adequacy"
            };
            string[] creators = new string[] { "cm1", "uw1", "admin1" };
            List<int> created = new List<int>();
            for (int k = 0; k < 32; k++)
            {
                string who = assignees[k % assignees.Length];
                Principal creator = P(creators[k % creators.Length]);
                bool useClaim = k % 2 == 0 && claimIds.Count > 0;
                string entityType = useClaim ? "Claim" : "Policy";
                int entityId = useClaim ? claimIds[k % claimIds.Count] : policies[(k * 11) % policies.Count].Id;
                DateTime due = asOf.AddDays(rnd.Next(-1, 60));
                int priority = 1 + k % 3;
                bool diary = k % 3 == 0;
                string title = titles[k % titles.Length];
                int tid = 0;
                At(asOf);
                if (Try("Task " + title, delegate { tid = app.Tasks.Create(creator, title, "Synthetic task created by the seed tool.", who, due, priority, diary, entityType, entityId); })) created.Add(tid);
            }
            for (int k = 0; k < created.Count; k += 4)
            {
                int tid = created[k];
                TaskItem t = store.Require<TaskItem>(tid);
                Try("Complete task " + tid, delegate { app.Tasks.Complete(P(t.AssignedTo), tid); });
            }
            foreach (string login in assignees)
            {
                Principal who = P(login);
                List<Notification> unread = app.Tasks.Notifications(who, true);
                if (unread.Count > 0)
                {
                    int nid = unread[unread.Count - 1].Id;
                    Try("Mark notification read", delegate { app.Tasks.MarkRead(who, nid); });
                }
            }
        }

        // ---- batch and finish ------------------------------------------------------------------------------

        private void RunBatchAndReview()
        {
            clock.Set(cap);
            report.Jobs.AddRange(app.Batch.RunAll(asOf, "seed-tool"));
            clock.Set(cap);
            Principal cm = P("cm1");
            List<Claim> queue = app.Claims.FraudQueue(cm);
            report.Notes.Add("Fraud review queue after the fraud job: " + queue.Count + " claim(s)");
            for (int i = 0; i < queue.Count && i < 2; i++)
            {
                int id = queue[i].Id;
                bool confirmed = i == 0;
                Try("Fraud review " + id, delegate { app.Claims.ReviewFraud(cm, id, confirmed, confirmed ? "Pattern matches known staged-theft indicators (synthetic)" : "Documents verified; claim cleared (synthetic)"); });
            }
        }

        private void LogSkipped()
        {
            int limit = Math.Min(report.Skipped.Count, 25);
            string correlation = Guid.NewGuid().ToString();
            for (int i = 0; i < limit; i++)
            {
                app.Errors.Log("Seed", report.Skipped[i], "seed-tool", correlation);
            }
        }

        public SeedReport Execute()
        {
            SeedUsersFirst();
            SeedConfiguration();
            SeedTreaties();
            SeedCustomers();
            SeedPolicies();
            PolicyChanges();
            SeedClaims();
            SeedBilling();
            SeedWorkflow();
            RunBatchAndReview();
            LogSkipped();
            report.Counts = DemoGuard.RowCounts(store);
            report.Notes.Add("Simulated 'today' for this data set: " + asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            report.Notes.Add("Steps skipped because a business rule refused them: " + report.Skipped.Count);
            return report;
        }

        private void SeedUsersFirst()
        {
            At(asOf.AddDays(-430));
            SeedUsers();
        }
    }
}
