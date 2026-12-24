// Customer and property web parts: bounded search, create/edit, detail with properties, policies and history.
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class CustomerSearchPart : PiPart
    {
        private List<Customer> results;

        protected override string AreaKey { get { return "customers"; } }
        protected override string Heading { get { return "Customers"; } }

        protected override void HandleGet()
        {
            if (Param("q") == "1")
            {
                results = App.Customers.Search(User, Param("last"), Param("postal"), Param("no"), 50);
            }
        }

        protected override void Act(string action)
        {
            if (action == "search")
            {
                Redirect(Url("q", "1", "last", Value("slast"), "postal", Value("spostal"), "no", Value("sno")));
                return;
            }
            if (action != "create") return;
            Customer c = new Customer();
            c.FirstName = Value("first");
            c.LastName = Value("last");
            c.Email = Value("email");
            c.Phone = Value("phone");
            c.Street = Value("street");
            c.City = Value("city");
            c.State = Value("state").ToUpperInvariant();
            c.Postal = Value("postal");
            c.DateOfBirth = Input.OptionalDate(Value("dob"), "Date of birth");
            int id = App.Customers.Create(User, c);
            Ok("Customer " + c.CustomerNo + " created (id " + id + ").");
        }

        protected override void Draw(StringBuilder sb)
        {
            sb.Append(TextBox("Last name contains", "slast", Param("last"), 60));
            sb.Append(TextBox("Postal code", "spostal", Param("postal"), 10));
            sb.Append(TextBox("Customer no.", "sno", Param("no"), 20));
            sb.Append(Button("search", "Search"));
            if (Param("q") == "1")
            {
                HtmlTable t = new HtmlTable("No customers match.", "Customer", "Name", "City", "State", "Postal", "Status");
                if (results != null)
                {
                    foreach (Customer c in results)
                    {
                        t.Add(Link(c.CustomerNo, "id", c.Id.ToString()), c.FullName, c.City, c.State, c.Postal, c.Status);
                    }
                }
                sb.Append(t.ToString());
                if (results != null && results.Count == 50) sb.Append("<p class=\"pi-note\">Showing the first 50 matches. Narrow the search.</p>");
            }
            if (Can(Roles.Agent, Roles.Underwriter))
            {
                sb.Append(FieldSet("New customer",
                    TextBox("First name", "first", V("first", ""), 60) + TextBox("Last name", "last", V("last", ""), 60)
                    + TextBox("E-mail", "email", V("email", ""), 120) + TextBox("Phone", "phone", V("phone", ""), 20)
                    + TextBox("Street", "street", V("street", ""), 80) + TextBox("City", "city", V("city", ""), 60)
                    + TextBox("State (2 letters)", "state", V("state", ""), 2) + TextBox("Postal code", "postal", V("postal", ""), 10)
                    + TextBox("Date of birth (yyyy-mm-dd, optional)", "dob", V("dob", ""), 10) + Button("create", "Create customer")));
            }
        }
    }

    public sealed class CustomerDetailPart : PiPart
    {
        private CustomerDetail detail;

        protected override string AreaKey { get { return "customers"; } }
        protected override string Heading { get { return "Customer detail"; } }

        private int CustomerId
        {
            get
            {
                return ParamInt("id");
            }
        }

        protected override void Act(string action)
        {
            int cid = PageId;
            if (action == "update")
            {
                Customer c = App.Customers.Detail(User, cid).Customer;
                c.FirstName = Value("first");
                c.LastName = Value("last");
                c.Email = Value("email");
                c.Phone = Value("phone");
                c.Street = Value("street");
                c.City = Value("city");
                c.State = Value("state").ToUpperInvariant();
                c.Postal = Value("postal");
                c.DateOfBirth = Input.OptionalDate(Value("dob"), "Date of birth");
                c.Version = Input.Int(Value("ver"), "Version");
                App.Customers.Update(User, c);
                Ok("Customer updated.");
            }
            else if (action == "addproperty")
            {
                Property p = new Property();
                p.CustomerId = cid;
                ReadProperty(p, "a");
                int id = App.Customers.AddProperty(User, p);
                Ok("Property " + p.PropertyNo + " added (id " + id + ").");
            }
            else if (action == "updateproperty")
            {
                Property p = new Property();
                p.Id = Input.Int(Value("pid"), "Property");
                p.CustomerId = cid;
                p.Version = Input.Int(Value("pver"), "Property version");
                ReadProperty(p, "e");
                App.Customers.UpdateProperty(User, p);
                Ok("Property updated.");
            }
        }

        private void ReadProperty(Property p, string n)
        {
            p.Street = Value(n + "pstreet");
            p.City = Value(n + "pcity");
            p.State = Value(n + "pstate").ToUpperInvariant();
            p.Postal = Value(n + "ppostal");
            p.YearBuilt = Input.Int(Value(n + "year"), "Year built");
            p.SquareFeet = Input.Int(Value(n + "sqft"), "Square feet");
            p.Construction = Value(n + "constr");
            p.Roof = Value(n + "roof");
            p.Stories = Input.Int(Value(n + "stories"), "Stories");
            p.ProtectionClass = Input.Int(Value(n + "pc"), "Protection class");
            p.HasSprinkler = Checked(n + "sprinkler");
            p.FloodZone = Value(n + "flood");
            p.ReplacementValue = Input.Decimal(Value(n + "rv"), "Replacement value");
        }

        protected override void Draw(StringBuilder sb)
        {
            int id = CustomerId;
            if (id == 0)
            {
                sb.Append("<p class=\"pi-empty\">Choose a customer from the search results.</p>");
                return;
            }
            detail = App.Customers.Detail(User, id);
            Customer c = detail.Customer;
            sb.Append(Html.Pairs("Customer", c.CustomerNo, "Name", c.FullName, "Status", c.Status, "Created", Text.Fmt(c.CreatedOn) + " by " + c.CreatedBy));

            if (Can(Roles.Agent, Roles.Underwriter))
            {
                sb.Append(FieldSet("Edit customer",
                    HiddenField("ver", c.Version.ToString())
                    + TextBox("First name", "first", V("first", c.FirstName), 60) + TextBox("Last name", "last", V("last", c.LastName), 60)
                    + TextBox("E-mail", "email", V("email", c.Email), 120) + TextBox("Phone", "phone", V("phone", c.Phone), 20)
                    + TextBox("Street", "street", V("street", c.Street), 80) + TextBox("City", "city", V("city", c.City), 60)
                    + TextBox("State", "state", V("state", c.State), 2) + TextBox("Postal code", "postal", V("postal", c.Postal), 10)
                    + TextBox("Date of birth (yyyy-mm-dd)", "dob", V("dob", Text.Fmt(c.DateOfBirth)), 10) + Button("update", "Save customer")));
            }

            sb.Append(Html.Heading("Properties"));
            HtmlTable props = new HtmlTable("No properties yet.", "Property", "Address", "Year", "Sq ft", "Construction", "Roof", "Flood", "Replacement value", "Risk score");
            foreach (Property p in detail.Properties)
            {
                props.Add(p.PropertyNo, p.Street + ", " + p.City + " " + p.State + " " + p.Postal, p.YearBuilt, p.SquareFeet, p.Construction, p.Roof, p.FloodZone, p.ReplacementValue, p.RiskScore);
            }
            sb.Append(props.ToString());

            if (Can(Roles.Agent, Roles.Underwriter))
            {
                sb.Append(FieldSet("Add property", PropertyFields(null, "a") + Button("addproperty", "Add property")));
                if (detail.Properties.Count > 0)
                {
                    Property first = detail.Properties[0];
                    string pick = Param("prop");
                    foreach (Property p in detail.Properties) if (p.PropertyNo == pick) first = p;
                    StringBuilder links = new StringBuilder();
                    foreach (Property p in detail.Properties) links.Append(Link(p.PropertyNo, "id", c.Id.ToString(), "prop", p.PropertyNo).Value).Append(' ');
                    sb.Append(FieldSet("Edit property " + first.PropertyNo,
                        "<p>" + links + "</p>" + HiddenField("pid", first.Id.ToString()) + HiddenField("pver", first.Version.ToString())
                        + PropertyFields(first, "e") + Button("updateproperty", "Save property")));
                }
            }

            sb.Append(Html.Heading("Policies"));
            HtmlTable pol = new HtmlTable("No policies yet.", "Policy", "Product", "Status", "Effective", "Expires", "Annual premium");
            foreach (Policy p in detail.Policies)
            {
                pol.Add(Html.Link(p.PolicyNo, AreaUrl("policies", "id", p.Id.ToString())), p.Product, p.Status, p.EffectiveDate, p.ExpirationDate, p.AnnualPremium);
            }
            sb.Append(pol.ToString());
            if (Can(Roles.Agent, Roles.Underwriter)) sb.Append("<p>").Append(Html.Link("Quote a policy", AreaUrl("policies", "cid", c.Id.ToString())).Value).Append("</p>");

            sb.Append(Html.Heading("History"));
            HtmlTable hist = new HtmlTable("No recorded history.", "When", "User", "Action", "Outcome");
            foreach (AuditEntry a in detail.History) hist.Add(a.At.ToString("yyyy-MM-dd HH:mm"), a.UserLogin, a.Action, a.Outcome);
            sb.Append(hist.ToString());
        }

        private string PropertyFields(Property p, string n)
        {
            bool edit = p != null;
            return TextBox("Street", n + "pstreet", V(n + "pstreet", edit ? p.Street : ""), 80) + TextBox("City", n + "pcity", V(n + "pcity", edit ? p.City : ""), 60)
                + TextBox("State", n + "pstate", V(n + "pstate", edit ? p.State : ""), 2) + TextBox("Postal code", n + "ppostal", V(n + "ppostal", edit ? p.Postal : ""), 10)
                + TextBox("Year built", n + "year", V(n + "year", edit ? p.YearBuilt.ToString() : ""), 4) + TextBox("Square feet", n + "sqft", V(n + "sqft", edit ? p.SquareFeet.ToString() : ""), 5)
                + Choice("Construction", n + "constr", CustomerService.Constructions, V(n + "constr", edit ? p.Construction : ""), false)
                + Choice("Roof", n + "roof", CustomerService.RoofTypes, V(n + "roof", edit ? p.Roof : ""), false)
                + TextBox("Stories", n + "stories", V(n + "stories", edit ? p.Stories.ToString() : "1"), 1) + TextBox("Protection class (1-10)", n + "pc", V(n + "pc", edit ? p.ProtectionClass.ToString() : "5"), 2)
                + Check("Sprinkler system", n + "sprinkler", edit && p.HasSprinkler)
                + Choice("Flood zone", n + "flood", CustomerService.FloodZones, V(n + "flood", edit ? p.FloodZone : "X"), false)
                + TextBox("Replacement value", n + "rv", V(n + "rv", edit ? Text.Fmt(p.ReplacementValue) : ""), 12);
        }
    }
}
