// Administration (users, settings, lookups, audit search) and operations (system information, batch jobs, logs).
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class UserAdminPart : PiPart
    {
        protected override string AreaKey { get { return "admin"; } }
        protected override string Heading { get { return "Users and roles"; } }

        private List<string> PostedRoles(string prefix)
        {
            List<string> roles = new List<string>();
            foreach (string r in Roles.All) if (Checked(prefix + r)) roles.Add(r);
            return roles;
        }

        protected override void Act(string action)
        {
            switch (action)
            {
                case "create":
                    App.Auth.CreateUser(User, Value("ulogin"), Value("uname"), Value("uemail"), Raw("upass"), PostedRoles("nr"));
                    Ok("User " + Value("ulogin") + " created.");
                    break;
                case "roles":
                    App.Admin.SetRoles(User, ArgInt("User"), PostedRoles("r" + ActionArg + "_"));
                    Ok("Roles saved.");
                    break;
                case "activate":
                    App.Admin.SetActive(User, ArgInt("User"), true);
                    Ok("User activated.");
                    break;
                case "deactivate":
                    App.Admin.SetActive(User, ArgInt("User"), false);
                    Ok("User deactivated. Their sessions stop working at the next request.");
                    break;
                case "unlock":
                    App.Admin.Unlock(User, ArgInt("User"));
                    Ok("Account unlocked.");
                    break;
                case "reset":
                    App.Auth.ResetPassword(User, ArgInt("User"), Raw("pw" + ActionArg));
                    Ok("Password reset. Ask the user to change it at next sign-in.");
                    break;
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Admin))
            {
                sb.Append("<p>User administration is available to administrators.</p>");
                return;
            }
            foreach (UserView u in App.Admin.Users(User))
            {
                StringBuilder roles = new StringBuilder();
                foreach (string r in Roles.All)
                {
                    roles.Append(Check(r, "r" + u.User.Id + "_" + r, u.Roles.Contains(r)));
                }
                string state = (u.User.Active ? "Active" : "Inactive") + (u.Locked ? ", locked" : string.Empty);
                string body = "<p>" + Html.Enc(u.User.DisplayName + " (" + u.User.Email + ") - " + state) + "</p>" + roles
                    + Button("roles", "Save roles", u.User.Id) + " "
                    + (u.User.Active ? Button("deactivate", "Deactivate", u.User.Id) : Button("activate", "Activate", u.User.Id)) + " "
                    + (u.Locked ? Button("unlock", "Unlock", u.User.Id) + " " : string.Empty)
                    + "<input type=\"password\" name=\"" + Html.Enc(Field("pw" + u.User.Id)) + "\" maxlength=\"100\" autocomplete=\"off\" aria-label=\"New password\" /> "
                    + Button("reset", "Reset password", u.User.Id);
                sb.Append(FieldSet(u.User.LoginName, body));
            }
            StringBuilder nr = new StringBuilder();
            foreach (string r in Roles.All) nr.Append(Check(r, "nr" + r, false));
            sb.Append(FieldSet("Create user", TextBox("Login name", "ulogin", V("ulogin", ""), 40) + TextBox("Display name", "uname", V("uname", ""), 80)
                + TextBox("E-mail", "uemail", V("uemail", ""), 100) + Secret("Initial password", "upass") + nr + Button("create", "Create user")));
        }
    }

    public sealed class SettingsAdminPart : PiPart
    {
        protected override string AreaKey { get { return "admin"; } }
        protected override string Heading { get { return "Business settings and lookups"; } }

        protected override void Act(string action)
        {
            if (action == "setting")
            {
                App.Admin.SetSetting(User, Value("skey"), Value("sval"));
                Ok("Setting " + Value("skey") + " saved.");
            }
            else if (action == "lookup")
            {
                App.Admin.SaveLookup(User, Value("lcat"), Value("lcode"), Value("llabel"), Checked("lactive"));
                Ok("Lookup value saved.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Auditor))
            {
                sb.Append("<p>Settings are visible to administrators and auditors.</p>");
                return;
            }
            HtmlTable t = new HtmlTable("No settings.", "Key", "Value", "Note");
            foreach (ConfigSetting c in App.Admin.Settings(User)) t.Add(c.Key, c.Value, c.Description);
            sb.Append(t.ToString());
            if (!Can(Roles.Admin)) return;
            sb.Append(FieldSet("Change a setting", TextBox("Key", "skey", V("skey", ""), 40) + TextBox("New value", "sval", V("sval", ""), 200) + Button("setting", "Save setting")));
            sb.Append(Html.Heading("Lookup values"));
            HtmlTable l = new HtmlTable("No lookup values.", "Category", "Code", "Label");
            foreach (string cat in SeedLookupCategories)
            {
                foreach (LookupValue v in App.Admin.Lookups(User, cat)) l.Add(v.Category, v.Code, v.Label);
            }
            sb.Append(l.ToString());
            sb.Append(FieldSet("Save a lookup value", TextBox("Category", "lcat", V("lcat", ""), 16) + TextBox("Code", "lcode", V("lcode", ""), 16)
                + TextBox("Label", "llabel", V("llabel", ""), 80) + Check("Active", "lactive", true) + Button("lookup", "Save lookup")));
        }

        private static readonly string[] SeedLookupCategories = { "LossType", "Product", "PayMethod", "Construction" };
    }

    public sealed class AuditSearchPart : PiPart
    {
        protected override string AreaKey { get { return "admin"; } }
        protected override string Heading { get { return "Audit trail"; } }

        protected override void Act(string action)
        {
            if (action == "search")
            {
                Redirect(Url("a", "1", "from", Value("afrom"), "to", Value("ato"), "user", Value("auser"), "act", Value("aact")));
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            if (!Can(Roles.Auditor))
            {
                sb.Append("<p>The audit trail is visible to auditors.</p>");
                return;
            }
            DateTime today = App.Clock.Today;
            string from = Param("from").Length > 0 ? Param("from") : Text.Fmt(today.AddDays(-7));
            string to = Param("to").Length > 0 ? Param("to") : Text.Fmt(today);
            sb.Append(FieldSet("Search", TextBox("From (yyyy-mm-dd)", "afrom", from, 10) + TextBox("To (yyyy-mm-dd)", "ato", to, 10)
                + TextBox("User login", "auser", Param("user"), 100) + TextBox("Action", "aact", Param("act"), 40) + Button("search", "Search")));
            if (Param("a") != "1") return;
            HtmlTable t = new HtmlTable("No audit entries match.", "Time", "User", "Action", "Entity", "Outcome", "Detail");
            foreach (AuditEntry e in App.Audit.Search(User, Input.Date(from, "From"), Input.Date(to, "To"), Param("user"), Param("act"), 200))
            {
                t.Add(e.At.ToString("yyyy-MM-dd HH:mm:ss"), e.UserLogin, e.Action, e.EntityType + " " + e.EntityId, e.Outcome, e.Detail);
            }
            sb.Append(t.ToString());
        }
    }

    public sealed class OperationsPart : PiPart
    {
        protected override string AreaKey { get { return "operations"; } }
        protected override string Heading { get { return "System and batch jobs"; } }

        protected override void Act(string action)
        {
            if (action == "run")
            {
                DateTime asOf = Text.IsBlank(Value("asof")) ? App.Clock.Today : Input.Date(Value("asof"), "As-of date");
                JobResult r = App.Batch.Run(User, Value("job"), asOf);
                Ok(r.JobName + " finished with status " + r.Status + ". " + r.Message);
            }
            else if (action == "stuck")
            {
                App.Batch.MarkStuckRunFailed(User, ArgInt("Run"));
                Ok("Run marked as failed. The job can be started again.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            SystemInfo i = App.Admin.Info(User);
            sb.Append(Html.Pairs("Datastore", i.Datastore, "Reachable", i.Reachable ? "Yes" : "No: " + i.Problem, "Version", i.Version,
                "Server time", i.Now.ToString("yyyy-MM-dd HH:mm:ss"), "Tables", i.Tables.ToString(), "Users", i.Users.ToString()));
            if (Can(Roles.Operator))
            {
                sb.Append(FieldSet("Run a job now", Choice("Job", "job", BatchRunner.JobOrder, V("job", ""), false)
                    + TextBox("As-of date (blank for today)", "asof", V("asof", ""), 10) + Button("run", "Run job")));
            }
            sb.Append(Html.Heading("Recent job runs"));
            HtmlTable t = new HtmlTable("No job has run yet.", "Id", "Job", "Started", "Finished", "Status", "Processed", "Failed", "Message", "");
            foreach (JobRun r in App.Admin.JobRuns(User, Param("job"), 25))
            {
                SafeHtml fix = new SafeHtml(r.Status == Status.Running && Can(Roles.Operator) ? Button("stuck", "Mark failed", r.Id) : string.Empty);
                t.Add(r.Id, r.JobName, r.StartedOn.ToString("yyyy-MM-dd HH:mm"), r.FinishedOn.HasValue ? r.FinishedOn.Value.ToString("yyyy-MM-dd HH:mm") : string.Empty,
                    r.Status, r.Processed, r.Failed, r.Message, fix);
            }
            sb.Append(t.ToString());
            sb.Append(Html.Heading("Recent errors"));
            HtmlTable e = new HtmlTable("No errors are logged.", "Time", "Source", "Message", "User", "Reference");
            foreach (ErrorLog x in App.Admin.Errors(User, 25)) e.Add(x.At.ToString("yyyy-MM-dd HH:mm:ss"), x.Source, x.Message, x.UserLogin, x.Correlation);
            sb.Append(e.ToString());
        }
    }
}
