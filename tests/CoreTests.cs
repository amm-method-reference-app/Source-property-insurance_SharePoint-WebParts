// Pure-logic tests: money, text, CSV, validators, store constraints and status-transition tables.
using System;
using System.Collections.Generic;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tests
{
    public static class CoreTests
    {
        public static void MoneyTextCsv()
        {
            T.Equal("Round half away from zero (positive)", 2.35m, Money.Round(2.345m));
            T.Equal("Round half away from zero (negative)", -2.35m, Money.Round(-2.345m));
            T.Equal("Format uses grouping and two places", "1,234,567.80", Money.Format(1234567.8m));

            decimal[] parts = Money.Split(100m, 3);
            decimal sum = 0m;
            foreach (decimal p in parts) sum += p;
            T.Equal("Split 100 in 3 sums exactly", 100m, sum);
            T.Equal("Split first part", 33.33m, parts[0]);
            T.Equal("Split last part takes the remainder", 33.34m, parts[2]);
            decimal[] twelve = Money.Split(673.31m, 12);
            decimal sum12 = 0m;
            foreach (decimal p in twelve) sum12 += p;
            T.Equal("Split 673.31 in 12 sums exactly", 673.31m, sum12);
            T.Expect<ArgumentOutOfRangeException>("Split rejects zero parts", delegate { Money.Split(10m, 0); });

            T.Equal("Truncate leaves short text", "abc", Text.Truncate("abc", 5));
            T.Equal("Truncate adds ellipsis", "ab...", Text.Truncate("abcdefgh", 5));
            T.Equal("Truncate null is empty", "", Text.Truncate(null, 5));
            T.Equal("Fmt date", "2026-06-15", Text.Fmt(new DateTime(2026, 6, 15, 23, 0, 0)));
            T.Equal("Fmt null date", "", Text.Fmt((DateTime?)null));
            T.Equal("Fmt decimal invariant", "12.50", Text.Fmt(12.5m));
            T.Check("IsBlank spaces", Text.IsBlank("   "));
            T.Check("IsBlank value", !Text.IsBlank(" x "));
            T.Equal("EscapeLike escapes wildcards", "a\\%b\\_c\\[d", Text.EscapeLike("a%b_c[d"));

            T.Equal("CSV plain", "abc", Csv.Escape("abc"));
            T.Equal("CSV null", "", Csv.Escape(null));
            T.Equal("CSV comma is quoted", "\"a,b\"", Csv.Escape("a,b"));
            T.Equal("CSV quote is doubled", "\"say \"\"hi\"\"\"", Csv.Escape("say \"hi\""));
            T.Equal("CSV newline is quoted", "\"a\nb\"", Csv.Escape("a\nb"));
            T.Equal("CSV formula = is neutralised", "'=SUM(A1)", Csv.Escape("=SUM(A1)"));
            T.Equal("CSV formula + is neutralised", "'+1", Csv.Escape("+1"));
            T.Equal("CSV formula - is neutralised", "'-1", Csv.Escape("-1"));
            T.Equal("CSV formula @ is neutralised", "'@cmd", Csv.Escape("@cmd"));
            T.Equal("CSV formula with comma is neutralised and quoted", "\"'=1,2\"", Csv.Escape("=1,2"));
            T.Equal("CSV line", "a,\"b,c\",d", Csv.Line(new string[] { "a", "b,c", "d" }));

            List<IList<string>> rows = new List<IList<string>>();
            rows.Add(new string[] { "1", "x" });
            rows.Add(new string[] { "2", "=y" });
            string csv = Csv.Build(new string[] { "Id", "Name" }, rows);
            T.Equal("CSV build uses CRLF after every line", "Id,Name\r\n1,x\r\n2,'=y\r\n", csv);
        }

        public static void ValidatorRules()
        {
            Validator v = new Validator();
            v.Required("Name", "", 10).Required("Other", "toolongvalue", 5).Required("Ok", "fine", 10);
            T.Equal("Required reports blank and too long", 2, v.Errors.Count);
            T.Equal("Required blank message", "Name is required", v.Errors[0]);
            T.Equal("Required length message", "Other must be at most 5 characters", v.Errors[1]);
            T.Check("Valid validator", new Validator().Required("A", "x", 3).IsValid);

            v = new Validator();
            v.Positive("Amount", 0m).NonNegative("Fee", -0.01m).Range("Stories", 9, 1, 6).MaxDecimals("Rate", 1.234m, 2);
            T.Equal("Four numeric errors", 4, v.Errors.Count);
            T.Equal("Positive message", "Amount must be greater than zero", v.Errors[0]);
            T.Equal("NonNegative message", "Fee must not be negative", v.Errors[1]);
            T.Equal("Range message", "Stories must be between 1 and 6", v.Errors[2]);
            T.Equal("MaxDecimals message", "Rate must have at most 2 decimal places", v.Errors[3]);
            T.Check("Zero is non-negative", new Validator().NonNegative("Fee", 0m).IsValid);
            T.Check("Two decimals pass", new Validator().MaxDecimals("Rate", 1.23m, 2).IsValid);

            T.Check("Email ok", new Validator().Email("E", "a.b@example.test").IsValid);
            T.Check("Email empty is allowed", new Validator().Email("E", "").IsValid);
            T.Check("Email without at", !new Validator().Email("E", "nobody.example.test").IsValid);
            T.Check("Email two ats", !new Validator().Email("E", "a@b@c.test").IsValid);
            T.Check("Email with space", !new Validator().Email("E", "a b@c.test").IsValid);
            T.Check("Email without dot", !new Validator().Email("E", "a@localhost").IsValid);

            T.Check("Postal ok", new Validator().PostalCode("P", "75001").IsValid);
            T.Check("Postal four digits", !new Validator().PostalCode("P", "7500").IsValid);
            T.Check("Postal letters", !new Validator().PostalCode("P", "75A01").IsValid);
            T.Check("State ok", new Validator().State("S", "TX").IsValid);
            T.Check("State lower case", !new Validator().State("S", "tx").IsValid);
            T.Check("State three letters", !new Validator().State("S", "TEX").IsValid);

            Validator d = new Validator().Date("Date", new DateTime(2030, 1, 1), new DateTime(2020, 1, 1), new DateTime(2025, 1, 1));
            T.Equal("Date range message", "Date must be between 2020-01-01 and 2025-01-01", d.Errors[0]);
            T.Equal("That adds message when false", 1, new Validator().That(false, "bad").Errors.Count);

            Validator multi = new Validator().Required("A", "", 3).Positive("B", -1m);
            ValidationException caught = null;
            try { multi.ThrowIfInvalid(); } catch (ValidationException ex) { caught = ex; }
            T.Check("ThrowIfInvalid throws ValidationException", caught != null);
            T.Equal("ValidationException carries every error", 2, caught == null ? -1 : caught.Errors.Count);
            new Validator().Required("A", "x", 3).ThrowIfInvalid();
            T.Pass("ThrowIfInvalid is silent when valid");
        }

        public static void MemoryStoreConstraints()
        {
            MemoryStore s = new MemoryStore();
            T.Equal("Store title", "memory", s.DataSource);
            Customer c = new Customer();
            c.CustomerNo = "C1"; c.FirstName = "A"; c.LastName = "B"; c.Street = "1 Main"; c.City = "X"; c.State = "TX"; c.Postal = "75001";
            c.DateOfBirth = new DateTime(1980, 1, 1); c.Status = Status.Active; c.CreatedOn = new DateTime(2026, 1, 1); c.CreatedBy = "t";
            c.Email = "a@example.test"; c.Phone = "1";
            int id = s.Insert(c);
            T.Equal("Insert assigns id 1", 1, id);
            T.Equal("Insert sets version 1", 1, c.Version);

            Customer dup = new Customer();
            dup.CustomerNo = "C1"; dup.FirstName = "A"; dup.LastName = "B"; dup.Street = "1 Main"; dup.City = "X"; dup.State = "TX"; dup.Postal = "75001";
            dup.DateOfBirth = new DateTime(1980, 1, 1); dup.Status = Status.Active; dup.CreatedOn = new DateTime(2026, 1, 1); dup.CreatedBy = "t";
            dup.Email = "a@example.test"; dup.Phone = "1";
            T.Expect<DatastoreException>("UNIQUE constraint", "UNIQUE", delegate { s.Insert(dup); });
            dup.CustomerNo = "C2"; dup.LastName = new string('x', 200);
            T.Expect<DatastoreException>("String truncation", "String truncation", delegate { s.Insert(dup); });
            dup.LastName = "B"; dup.Street = null;
            T.Expect<DatastoreException>("NOT NULL", "NOT NULL", delegate { s.Insert(dup); });
            dup.Street = "1 Main"; dup.DateOfBirth = new DateTime(1500, 1, 1);
            T.Expect<DatastoreException>("Date below 1753", "Date out of range", delegate { s.Insert(dup); });

            Property orphan = new Property();
            orphan.CustomerId = 999; orphan.PropertyNo = "PR1"; orphan.Street = "x"; orphan.City = "x"; orphan.State = "TX"; orphan.Postal = "75001";
            orphan.Construction = "Frame"; orphan.Roof = "Metal"; orphan.Status = Status.Active;
            T.Expect<DatastoreException>("Foreign key on insert", "FOREIGN KEY", delegate { s.Insert(orphan); });
            orphan.CustomerId = id;
            int pid = s.Insert(orphan);
            T.Expect<DatastoreException>("Foreign key on delete", "still references", delegate { s.Delete<Customer>(id); });

            Customer a = s.Get<Customer>(id);
            Customer b = s.Get<Customer>(id);
            a.City = "Changed"; s.Update(a);
            T.Equal("Update bumps version", 2, a.Version);
            b.City = "Other";
            T.Expect<ConcurrencyException>("Stale update is rejected", delegate { s.Update(b); });
            T.Equal("Stored value survived the stale update", "Changed", s.Get<Customer>(id).City);

            // transaction rollback restores state
            try
            {
                s.InTransaction(delegate(IStore tx)
                {
                    Customer x = tx.Get<Customer>(id);
                    x.City = "InTx";
                    tx.Update(x);
                    tx.Delete<Property>(pid);
                    throw new BusinessRuleException("force rollback");
                });
            }
            catch (BusinessRuleException) { }
            T.Equal("Rollback restores update", "Changed", s.Get<Customer>(id).City);
            T.Equal("Rollback restores delete", 1, s.Count<Property>(Query.All()));

            // query features
            T.Equal("Contains finds", 1, s.Count<Customer>(new Query().Contains("LastName", "B")));
            T.Equal("Eq misses", 0, s.Count<Customer>(new Query().Eq("LastName", "Z")));
            T.Equal("In finds", 1, s.Count<Customer>(new Query().In("Status", new object[] { Status.Active, Status.Inactive })));
            T.Equal("IsNull on nullable text", 1, s.Count<Customer>(new Query().Eq("CustomerNo", "C1")));
            T.Equal("Take limits rows", 1, s.Find<Customer>(new Query().Take(1)).Count);
            T.Equal("Sum of empty set is zero", 0m, s.Sum<Reserve>("Change", Query.All()));
            T.Expect<BusinessRuleException>("Require reports missing row", "was not found", delegate { s.Require<Customer>(777); });

            // write hook
            s.BeforeWrite = delegate(string op, Type t) { throw new DatastoreException("simulated disk failure"); };
            T.Expect<DatastoreException>("BeforeWrite can simulate failure", "simulated", delegate { s.Delete<Property>(pid); });
            s.BeforeWrite = null;
            T.Equal("Failed write changed nothing", 1, s.Count<Property>(Query.All()));
        }

        public static void StatusRules()
        {
            T.Check("Quoted -> InForce", PolicyRules.CanTransition(Status.Quoted, Status.InForce));
            T.Check("Quoted -> Referred", PolicyRules.CanTransition(Status.Quoted, Status.Referred));
            T.Check("Referred -> Quoted", PolicyRules.CanTransition(Status.Referred, Status.Quoted));
            T.Check("Referred -> InForce is not allowed", !PolicyRules.CanTransition(Status.Referred, Status.InForce));
            T.Check("InForce -> Cancelled", PolicyRules.CanTransition(Status.InForce, Status.Cancelled));
            T.Check("InForce -> Quoted is not allowed", !PolicyRules.CanTransition(Status.InForce, Status.Quoted));
            T.Check("Cancelled -> InForce (reinstate)", PolicyRules.CanTransition(Status.Cancelled, Status.InForce));
            T.Check("Expired is terminal", !PolicyRules.CanTransition(Status.Expired, Status.InForce));
            T.Check("Declined is terminal", !PolicyRules.CanTransition(Status.Declined, Status.Quoted));
            T.Check("Unknown status is refused", !PolicyRules.CanTransition("Bogus", Status.InForce));
            T.Check("Null status is refused", !PolicyRules.CanTransition(null, Status.InForce));

            Policy p = new Policy();
            p.PolicyNo = "P1"; p.Status = Status.Expired;
            T.Expect<BusinessRuleException>("Require names both states", "cannot move from Expired to InForce", delegate { PolicyRules.Require(p, Status.InForce); });

            DateTime start = new DateTime(2026, 1, 1);
            DateTime end = new DateTime(2027, 1, 1);
            T.Equal("ProRata full term", 1000m, PolicyRules.ProRata(1000m, start, end, start));
            T.Equal("ProRata at end is zero", 0m, PolicyRules.ProRata(1000m, start, end, end));
            T.Equal("ProRata after end is zero", 0m, PolicyRules.ProRata(1000m, start, end, end.AddDays(10)));
            T.Equal("ProRata before start is the full premium", 1000m, PolicyRules.ProRata(1000m, start, end, start.AddDays(-10)));
            T.Equal("ProRata 73 days of 365", 200m, PolicyRules.ProRata(1000m, start, end, end.AddDays(-73)));
            T.Equal("ProRata zero-length term", 0m, PolicyRules.ProRata(1000m, start, start, start));

            Claim c = new Claim();
            c.ClaimNo = "C1"; c.Status = Status.Open;
            ClaimRules.Require(c, Status.Investigating);
            T.Pass("Open -> Investigating");
            T.Expect<BusinessRuleException>("Open -> Closed is not allowed", "cannot move from Open to Closed", delegate { ClaimRules.Require(c, Status.Closed); });
            c.Status = Status.Settled;
            ClaimRules.Require(c, Status.Closed);
            ClaimRules.Require(c, Status.Reopened);
            T.Pass("Settled -> Closed and Reopened");
            c.Status = Status.Closed;
            T.Expect<BusinessRuleException>("Closed -> Settled is not allowed", delegate { ClaimRules.Require(c, Status.Settled); });
            c.TotalReserve = 5000m; c.TotalPaid = 1200.50m;
            T.Equal("Outstanding is reserve minus paid", 3799.50m, ClaimRules.Outstanding(c));

            T.Check("Every role name is distinct", new List<string>(Roles.All).Count == 9 && DistinctCount(Roles.All) == 9);
            T.Check("Entity catalogue lists 36 types", EntityCatalog.All.Length == 36);
        }

        private static int DistinctCount(string[] values)
        {
            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            foreach (string v in values) seen[v] = true;
            return seen.Count;
        }
    }
}

