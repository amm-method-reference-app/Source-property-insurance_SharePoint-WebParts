// Shared test fixture: one isolated MemoryStore per group, a fixed clock (2026-06-15 10:00, a Monday), cheap password
// hashing, a temporary document folder and one principal per role. Dates in the tests are offsets from Fx.Today.
using System;
using System.Collections.Generic;
using System.IO;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tests
{
    public sealed class Fx : IDisposable
    {
        public const string Pw = "Passw0rd-test";
        public static readonly DateTime Start = new DateTime(2026, 6, 15, 10, 0, 0);

        public readonly MemoryStore Store = new MemoryStore();
        public readonly FixedClock Clock = new FixedClock(Start);
        public readonly AppServices App;
        public readonly string DocFolder;
        public readonly Dictionary<string, Principal> People = new Dictionary<string, Principal>();

        public Principal Admin, Oper, Uw, Uw2, Agent, Adj, Adj2, Cm, Bill, Bill2, Reins, Auditor;
        public int BatchUserId;

        private static int seq;

        public DateTime Today { get { return Clock.Today; } }

        public Fx()
        {
            Store.DatabaseName = "PropertyInsuranceDemo";
            DocFolder = Path.Combine(Path.GetTempPath(), "pi-tests-" + Guid.NewGuid().ToString("N"));
            SecurityOptions so = new SecurityOptions();
            so.Iterations = 1000;
            App = new AppServices(Store, Clock, so, DocFolder);

            AppUser a = new AppUser();
            a.LoginName = "admin1"; a.DisplayName = "Test Administrator"; a.Email = "admin1@example.test"; a.Active = true; a.CreatedOn = Clock.Now;
            int adminId = Store.Insert(a);
            string salt = PasswordHasher.NewSalt();
            Credential c = new Credential();
            c.UserId = adminId; c.Salt = salt; c.Hash = PasswordHasher.Derive(Pw, salt, so.Iterations); c.Iterations = so.Iterations; c.ChangedOn = Clock.Now;
            Store.Insert(c);
            UserRole r = new UserRole();
            r.UserId = adminId; r.Role = Roles.Admin;
            Store.Insert(r);
            Admin = Make(adminId, "admin1", Roles.Admin);

            BatchUserId = User(BatchRunner.SystemLogin, Roles.Operator).UserId;
            Oper = User("oper1", Roles.Operator);
            Uw = User("uw1", Roles.Underwriter);
            Uw2 = User("uw2", Roles.Underwriter);
            Agent = User("agent1", Roles.Agent);
            Adj = User("adj1", Roles.Adjuster);
            Adj2 = User("adj2", Roles.Adjuster);
            Cm = User("cm1", Roles.ClaimsManager, Roles.Adjuster);
            Bill = User("billing1", Roles.Billing);
            Bill2 = User("billing2", Roles.Billing);
            Reins = User("reins1", Roles.Reinsurance);
            Auditor = User("auditor1", Roles.Auditor);

            SeedFactors();
            AddTemplate("WELCOME", "Welcome letter", "Welcome - policy {PolicyNo}", "Dear {CustomerName}, policy {PolicyNo} premium {Premium} expires {ExpirationDate}. {Sender} {Today}");
            AddTemplate("CLAIMACK", "Claim acknowledgement", "We received claim {ClaimNo}", "Dear {CustomerName}, claim {ClaimNo} under {PolicyNo} was received. {Sender}");
            AddTemplate("BROKEN", "Broken template", "Broken {Nope}", "Body");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(DocFolder)) Directory.Delete(DocFolder, true); } catch (IOException) { }
        }

        public static Principal Make(int id, string login, params string[] roles)
        {
            Principal p = new Principal();
            p.UserId = id; p.LoginName = login; p.DisplayName = login;
            foreach (string role in roles) p.Roles.Add(role);
            return p;
        }

        public Principal User(string login, params string[] roles)
        {
            int id = App.Auth.CreateUser(Admin, login, login + " (test)", login + "@example.test", Pw, roles);
            Principal p = Make(id, login, roles);
            People[login] = p;
            return p;
        }

        private void AddTemplate(string code, string name, string subject, string body)
        {
            Template t = new Template();
            t.Code = code; t.Name = name; t.Subject = subject; t.Body = body; t.Active = true;
            Store.Insert(t);
        }

        private void Factors(string category, string[] keys, decimal[] values)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                RatingFactor f = new RatingFactor();
                f.Category = category; f.FactorKey = keys[i]; f.Factor = values[i]; f.Active = true;
                App.Underwriting.SaveRatingFactor(Admin, f);
            }
        }

        private void SeedFactors()
        {
            Factors("Construction", new string[] { "Frame", "Masonry", "Superior" }, new decimal[] { 1.15m, 1.00m, 0.85m });
            Factors("Protection", new string[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" },
                new decimal[] { 0.80m, 0.85m, 0.90m, 0.95m, 1.00m, 1.05m, 1.12m, 1.20m, 1.30m, 1.40m });
            Factors("Sprinkler", new string[] { "Yes", "No" }, new decimal[] { 0.90m, 1.00m });
            Factors("Flood", new string[] { "X", "B", "A", "AE", "V" }, new decimal[] { 1.00m, 1.05m, 1.25m, 1.45m, 1.80m });
            Factors("Roof", new string[] { "Asphalt", "Metal", "Tile", "Slate" }, new decimal[] { 1.05m, 0.90m, 0.95m, 0.92m });
            Factors("Deductible", new string[] { "500", "1000", "2500", "5000" }, new decimal[] { 1.12m, 1.00m, 0.90m, 0.80m });
        }

        // ---- builders ------------------------------------------------------------------------------------

        public Customer NewCustomerData(string last)
        {
            int n = ++seq;
            Customer c = new Customer();
            c.FirstName = "Alex"; c.LastName = last;
            c.Email = "alex" + n + "@example.test"; c.Phone = "555-0100";
            c.Street = n + " Elm Street"; c.City = "Dallas"; c.State = "TX"; c.Postal = "75001";
            c.DateOfBirth = new DateTime(1980, 3, 4);
            return c;
        }

        public int MakeCustomer() { return MakeCustomer("Tester" + (seq + 1)); }

        public int MakeCustomer(string last)
        {
            return App.Customers.Create(Agent, NewCustomerData(last));
        }

        public Property NewPropertyData(int customerId, decimal replacementValue)
        {
            Property p = new Property();
            p.CustomerId = customerId;
            p.Street = (++seq) + " Maple Court"; p.City = "Dallas"; p.State = "TX"; p.Postal = "75001";
            p.YearBuilt = 2005; p.SquareFeet = 2000; p.Construction = "Masonry"; p.Roof = "Asphalt"; p.Stories = 2;
            p.ProtectionClass = 4; p.HasSprinkler = true; p.FloodZone = "X"; p.ReplacementValue = replacementValue;
            return p;
        }

        public int MakeProperty(int customerId) { return MakeProperty(customerId, 300000m); }

        public int MakeProperty(int customerId, decimal replacementValue)
        {
            return App.Customers.AddProperty(Agent, NewPropertyData(customerId, replacementValue));
        }

        public QuoteRequest Request(int customerId, int propertyId, int effectiveOffsetDays)
        {
            QuoteRequest q = new QuoteRequest();
            q.CustomerId = customerId; q.PropertyId = propertyId; q.Product = "HO3";
            q.EffectiveDate = Today.AddDays(effectiveOffsetDays); q.Deductible = 1000m; q.AgentCode = "AG1";
            return q;
        }

        /// <summary>Customer + default property (300,000, annual premium 673.31) + quote; returns the policy id.</summary>
        public int QuotedPolicy(int effectiveOffsetDays)
        {
            int cust = MakeCustomer();
            int prop = MakeProperty(cust);
            return App.Policies.Quote(Agent, Request(cust, prop, effectiveOffsetDays));
        }

        public int BoundPolicy(int installments, int effectiveOffsetDays)
        {
            int id = QuotedPolicy(effectiveOffsetDays);
            App.Policies.Bind(Agent, id, installments);
            return id;
        }

        public Invoice FirstInvoice(int policyId)
        {
            return Store.First<Invoice>(new Query().Eq("PolicyId", policyId).Eq("Kind", "Premium").Asc("Installment"));
        }

        public int NewClaim(int policyId, int lossOffsetDays, string lossType)
        {
            FnolRequest f = new FnolRequest();
            f.PolicyId = policyId; f.LossDate = Today.AddDays(lossOffsetDays); f.LossType = lossType; f.Description = "Synthetic loss for testing";
            return App.Claims.ReportLoss(Adj, f);
        }

        /// <summary>Bound policy effective 20 days ago with one claim whose loss was 10 days ago.</summary>
        public int MakeClaim()
        {
            int policy = BoundPolicy(1, -20);
            return NewClaim(policy, -10, "Water");
        }

        public int MakePaidClaim(decimal amount)
        {
            int claim = MakeClaim();
            if (amount > 2500m) App.Claims.ChangeReserve(Cm, claim, "Indemnity", amount - 2500m, "Test reserve");
            int pay = App.Claims.RequestPayment(Adj, claim, "Synthetic Payee", "Indemnity", amount);
            App.Claims.ApprovePayment(Adj2, pay);
            App.Claims.IssuePayment(Adj, pay);
            return claim;
        }

        public void AddTreaty(string no, decimal share, decimal retention, decimal limit)
        {
            Treaty t = new Treaty();
            t.TreatyNo = no; t.Name = "Test treaty " + no; t.Reinsurer = "Synthetic Re";
            t.CededShare = share; t.RetentionLimit = retention; t.TreatyLimit = limit;
            t.EffectiveFrom = Today.AddYears(-1); t.EffectiveTo = Today.AddYears(3); t.Active = true;
            App.Reinsurance.SaveTreaty(Reins, t);
        }

        public decimal SumPremiumInvoices(int policyId)
        {
            return Store.Sum<Invoice>("Amount", new Query().Eq("PolicyId", policyId).Eq("Kind", "Premium").Ne("Status", Status.Void));
        }

        public string[] Files()
        {
            return Directory.Exists(DocFolder) ? Directory.GetFiles(DocFolder) : new string[0];
        }
    }
}

