// Sign-in, navigation, dashboard and account parts. These appear on every page ("*") or on the home page.
using System;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class SignInPart : PiPart
    {
        protected override string AreaKey { get { return "*"; } }
        protected override string Heading { get { return "Property Insurance - sign in"; } }
        protected override bool AllowAnonymous { get { return true; } }

        protected override void Act(string action)
        {
            if (action == "login")
            {
                string token = App.Auth.Login(Value("login"), Raw("password"));
                WebContext.SignIn(token);
                Ok("Signed in.");
            }
            else if (action == "logout")
            {
                WebContext.SignOut();
                Ok("Signed out.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (User != null)
            {
                sb.Append("<p>Signed in as <strong>").Append(Html.Enc(User.DisplayName)).Append("</strong> (")
                  .Append(Html.Enc(Join(User.Roles))).Append("). ").Append(Button("logout", "Sign out")).Append("</p>");
                return;
            }
            sb.Append("<p class=\"pi-note\">Non-production training system. Synthetic data only.</p>");
            sb.Append(TextBox("User name", "login", string.Empty, 50));
            sb.Append(Secret("Password", "password"));
            sb.Append(Button("login", "Sign in"));
        }
    }

    public sealed class NavigationPart : PiPart
    {
        protected override string AreaKey { get { return "*"; } }
        protected override string Heading { get { return "Menu"; } }
        protected override bool AllowAnonymous { get { return true; } }

        protected override void Draw(StringBuilder sb)
        {
            if (User == null) return;
            sb.Append("<ul class=\"pi-nav\">");
            foreach (AreaInfo a in Areas.All)
            {
                if (!a.VisibleTo(User)) continue;
                sb.Append("<li").Append(a.Key == CurrentArea ? " class=\"pi-on\"" : "").Append(">")
                  .Append(Html.Link(a.Label, AreaUrl(a.Key)).Value).Append("</li>");
            }
            sb.Append("</ul>");
        }
    }

    public sealed class DashboardPart : PiPart
    {
        protected override string AreaKey { get { return "home"; } }
        protected override string Heading { get { return "Dashboard"; } }

        protected override void Draw(StringBuilder sb)
        {
            DashboardData d = App.Dashboard.Load(User);
            sb.Append(Html.Pairs(
                "Customers", d.Customers.ToString(), "Policies", d.Policies.ToString(), "Policies in force", d.InForce.ToString(),
                "Premium in force", Money.Format(d.PremiumInForce), "Open claims", d.OpenClaims.ToString(),
                "Open reserves", Money.Format(d.ReservesOpen), "Paid to date", Money.Format(d.PaidToDate),
                "Pending referrals", d.PendingReferrals.ToString(), "Fraud reviews", d.FraudReviews.ToString(),
                "Overdue invoices", d.OverdueInvoices.ToString(), "Receivable", Money.Format(d.Receivable),
                "Open tasks", d.OpenTasks.ToString(), "Generated", d.GeneratedAt.ToString("yyyy-MM-dd HH:mm")));
        }
    }

    public sealed class AccountPart : PiPart
    {
        protected override string AreaKey { get { return "home"; } }
        protected override string Heading { get { return "My account"; } }

        protected override void Act(string action)
        {
            if (action != "password") return;
            string next = Raw("next");
            if (next != Raw("confirm")) throw new ValidationException(new string[] { "The new password and its confirmation differ." });
            App.Auth.ChangePassword(User, Raw("current"), next);
            Ok("Password changed.");
        }

        protected override void Draw(StringBuilder sb)
        {
            sb.Append(Html.Pairs("User", User.LoginName, "Name", User.DisplayName, "Roles", Join(User.Roles)));
            sb.Append(FieldSet("Change password",
                Secret("Current password", "current") + Secret("New password (at least " + App.SecurityOptions.MinPasswordLength + " characters)", "next")
                + Secret("Confirm new password", "confirm") + Button("password", "Change password")));
        }
    }
}
