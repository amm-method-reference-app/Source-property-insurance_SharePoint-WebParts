// Customers and insured properties: bounded search, create/edit with duplicate checks, details and history.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class CustomerDetail
    {
        public Customer Customer;
        public List<Property> Properties = new List<Property>();
        public List<Policy> Policies = new List<Policy>();
        public List<AuditEntry> History = new List<AuditEntry>();
    }

    public sealed class CustomerService : ServiceBase
    {
        public static readonly string[] Constructions = { "Frame", "Masonry", "Superior" };
        public static readonly string[] RoofTypes = { "Asphalt", "Metal", "Tile", "Slate" };
        public static readonly string[] FloodZones = { "X", "B", "A", "AE", "V" };

        public CustomerService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public List<Customer> Search(Principal caller, string lastName, string postal, string customerNo, int limit)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(customerNo)) q.Eq("CustomerNo", customerNo.Trim());
            if (!Text.IsBlank(lastName)) q.Contains("LastName", lastName.Trim());
            if (!Text.IsBlank(postal)) q.Eq("Postal", postal.Trim());
            q.Asc("LastName").Asc("FirstName").Take(SearchLimit(limit));
            return Store.Find<Customer>(q);
        }

        private void ValidateCustomer(Customer c)
        {
            Validator v = new Validator()
                .Required("First name", c.FirstName, 60)
                .Required("Last name", c.LastName, 60)
                .Optional("E-mail", c.Email, 120).Email("E-mail", c.Email)
                .Optional("Phone", c.Phone, 20)
                .Required("Street", c.Street, 80)
                .Required("City", c.City, 60)
                .State("State", c.State)
                .PostalCode("Postal code", c.Postal);
            if (c.DateOfBirth.HasValue)
            {
                v.Date("Date of birth", c.DateOfBirth.Value, Clock.Today.AddYears(-110), Clock.Today.AddYears(-18));
            }
            v.ThrowIfInvalid();
        }

        /// <summary>Duplicate rule: same first name, last name and postal code, or the same e-mail address.</summary>
        public Customer FindDuplicate(Customer c)
        {
            foreach (Customer other in Store.Find<Customer>(new Query().Eq("LastName", c.LastName.Trim()).Eq("Postal", c.Postal)))
            {
                if (other.Id != c.Id && string.Equals(other.FirstName.Trim(), c.FirstName.Trim(), StringComparison.OrdinalIgnoreCase)) return other;
            }
            if (!Text.IsBlank(c.Email))
            {
                foreach (Customer other in Store.Find<Customer>(new Query().Eq("Email", c.Email.Trim())))
                {
                    if (other.Id != c.Id) return other;
                }
            }
            return null;
        }

        public int Create(Principal caller, Customer c)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            ValidateCustomer(c);
            Customer dup = FindDuplicate(c);
            if (dup != null) throw new BusinessRuleException("Possible duplicate of customer " + dup.CustomerNo);
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                c.CustomerNo = Numbering.Next(s, "Customer", "C", 6);
                c.Status = Status.Active;
                c.CreatedOn = Clock.Now;
                c.CreatedBy = caller.LoginName;
                return s.Insert(c);
            });
            Audit.Record(caller.LoginName, "CreateCustomer", "Customer", id, "OK", c.CustomerNo);
            return id;
        }

        public void Update(Principal caller, Customer c)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            ValidateCustomer(c);
            Customer dup = FindDuplicate(c);
            if (dup != null) throw new BusinessRuleException("Possible duplicate of customer " + dup.CustomerNo);
            Store.InTransaction(delegate(IStore s)
            {
                Customer current = s.Require<Customer>(c.Id);
                current.FirstName = c.FirstName;
                current.LastName = c.LastName;
                current.Email = c.Email;
                current.Phone = c.Phone;
                current.Street = c.Street;
                current.City = c.City;
                current.State = c.State;
                current.Postal = c.Postal;
                current.DateOfBirth = c.DateOfBirth;
                current.Version = c.Version;
                s.Update(current);
                c.Version = current.Version;
            });
            Audit.Record(caller.LoginName, "UpdateCustomer", "Customer", c.Id, "OK", null);
        }

        public CustomerDetail Detail(Principal caller, int customerId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor);
            CustomerDetail d = new CustomerDetail();
            d.Customer = Store.Require<Customer>(customerId);
            d.Properties = Store.Find<Property>(new Query().Eq("CustomerId", customerId).Asc("PropertyNo"));
            d.Policies = Store.Find<Policy>(new Query().Eq("CustomerId", customerId).Desc("EffectiveDate"));
            d.History = Store.Find<AuditEntry>(new Query().Eq("EntityType", "Customer").Eq("EntityId", customerId).Desc("At").Take(50));
            return d;
        }

        private void ValidateProperty(Property p)
        {
            Validator v = new Validator()
                .Required("Street", p.Street, 80).Required("City", p.City, 60).State("State", p.State).PostalCode("Postal code", p.Postal)
                .Range("Year built", p.YearBuilt, 1850, Clock.Today.Year)
                .Range("Square feet", p.SquareFeet, 300, 20000)
                .Range("Stories", p.Stories, 1, 6)
                .Range("Protection class", p.ProtectionClass, 1, 10)
                .Positive("Replacement value", p.ReplacementValue).MaxDecimals("Replacement value", p.ReplacementValue, 2)
                .That(Array.IndexOf(Constructions, p.Construction) >= 0, "Construction must be Frame, Masonry or Superior")
                .That(Array.IndexOf(RoofTypes, p.Roof) >= 0, "Roof must be Asphalt, Metal, Tile or Slate")
                .That(Array.IndexOf(FloodZones, p.FloodZone) >= 0, "Flood zone must be X, B, A, AE or V");
            v.ThrowIfInvalid();
        }

        public int AddProperty(Principal caller, Property p)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            ValidateProperty(p);
            Store.Require<Customer>(p.CustomerId);
            foreach (Property other in Store.Find<Property>(new Query().Eq("CustomerId", p.CustomerId).Eq("Postal", p.Postal)))
            {
                if (string.Equals(other.Street.Trim(), p.Street.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessRuleException("This customer already has property " + other.PropertyNo + " at that address");
                }
            }
            RatingEngine engine = new RatingEngine(Store, Clock);
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                p.PropertyNo = Numbering.Next(s, "Property", "P", 6);
                p.Status = Status.Active;
                p.RiskScore = engine.Rate(p, 1000m).RiskScore;
                return s.Insert(p);
            });
            Audit.Record(caller.LoginName, "AddProperty", "Property", id, "OK", p.PropertyNo);
            return id;
        }

        public void UpdateProperty(Principal caller, Property p)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter);
            ValidateProperty(p);
            RatingEngine engine = new RatingEngine(Store, Clock);
            Store.InTransaction(delegate(IStore s)
            {
                Property current = s.Require<Property>(p.Id);
                current.Street = p.Street;
                current.City = p.City;
                current.State = p.State;
                current.Postal = p.Postal;
                current.YearBuilt = p.YearBuilt;
                current.SquareFeet = p.SquareFeet;
                current.Construction = p.Construction;
                current.Roof = p.Roof;
                current.Stories = p.Stories;
                current.ProtectionClass = p.ProtectionClass;
                current.HasSprinkler = p.HasSprinkler;
                current.FloodZone = p.FloodZone;
                current.ReplacementValue = p.ReplacementValue;
                current.RiskScore = engine.Rate(current, 1000m).RiskScore;
                current.Version = p.Version;
                s.Update(current);
                p.Version = current.Version;
            });
            Audit.Record(caller.LoginName, "UpdateProperty", "Property", p.Id, "OK", null);
        }
    }
}
