// Tasks, diaries and notifications, and filtered reports with CSV export.
using System;
using System.Collections.Generic;
using System.Text;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class TaskListPart : PiPart
    {
        protected override string AreaKey { get { return "workflow"; } }
        protected override string Heading { get { return "My tasks and diary"; } }

        protected override void Act(string action)
        {
            if (action == "done")
            {
                App.Tasks.Complete(User, ArgInt("Task"));
                Ok("Task completed.");
            }
            else if (action == "create")
            {
                string type = Value("ttype");
                int entityId = 0;
                if (!Text.IsBlank(type) && !Text.IsBlank(Value("tno"))) entityId = EntityRef.Resolve(App, User, type, Value("tno"));
                App.Tasks.Create(User, Value("ttitle"), Value("tnotes"), Text.IsBlank(Value("tto")) ? User.LoginName : Value("tto"),
                    Input.Date(Value("tdue"), "Due date"), Input.Int(Value("tprio"), "Priority"), Checked("tdiary"), type, entityId);
                Ok("Saved.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            bool all = Param("done") == "1";
            sb.Append("<p>").Append(Link(all ? "Hide completed" : "Show completed", "done", all ? "" : "1").Value).Append("</p>");
            HtmlTable t = new HtmlTable("You have no open tasks.", "Due", "Priority", "Kind", "Title", "Linked to", "Status", "");
            DateTime today = App.Clock.Today;
            foreach (TaskItem x in App.Tasks.ForUser(User, User.LoginName, all))
            {
                string overdue = x.Status != Status.Done && x.DueDate < today ? " (overdue)" : string.Empty;
                string link = Text.IsBlank(x.EntityType) ? string.Empty : x.EntityType + " " + x.EntityId;
                SafeHtml button = new SafeHtml(x.Status == Status.Done ? string.Empty : Button("done", "Complete", x.Id));
                t.Add(Text.Fmt(x.DueDate) + overdue, x.Priority, x.IsDiary ? "Diary" : "Task", x.Title, link, x.Status, button);
            }
            sb.Append(t.ToString());
            sb.Append(FieldSet("New task or diary entry",
                TextBox("Title", "ttitle", V("ttitle", ""), 120) + TextBox("Notes", "tnotes", V("tnotes", ""), 400)
                + TextBox("Assign to (login, blank for me)", "tto", V("tto", ""), 100)
                + TextBox("Due (yyyy-mm-dd)", "tdue", V("tdue", Text.Fmt(App.Clock.Today.AddDays(7))), 10)
                + Choice("Priority (1 high, 3 low)", "tprio", new string[] { "1", "2", "3" }, V("tprio", "2"), false)
                + Choice("Linked record type", "ttype", new string[] { "", "Customer", "Policy", "Claim" }, V("ttype", ""), false)
                + TextBox("Linked record number", "tno", V("tno", ""), 24) + Check("This is a diary entry", "tdiary", false)
                + Button("create", "Save")));
        }
    }

    public sealed class NotificationPart : PiPart
    {
        protected override string AreaKey { get { return "workflow"; } }
        protected override string Heading { get { return "Notifications"; } }

        protected override void Act(string action)
        {
            if (action == "read")
            {
                App.Tasks.MarkRead(User, ArgInt("Notification"));
                Ok("Marked as read.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            HtmlTable t = new HtmlTable("You have no notifications.", "When", "Message", "");
            foreach (Notification n in App.Tasks.Notifications(User, false))
            {
                t.Add(n.CreatedOn, n.IsRead ? n.Message : "NEW: " + n.Message, new SafeHtml(n.IsRead ? string.Empty : Button("read", "Mark read", n.Id)));
            }
            sb.Append(t.ToString());
        }
    }

    public sealed class ReportsPart : PiPart
    {
        private static readonly string[] Kinds = { "Policies", "Claims", "Billing", "Aging", "Jobs" };

        protected override string AreaKey { get { return "reports"; } }
        protected override string Heading { get { return "Reports"; } }

        private ReportTable Build(string kind, string status, string from, string to, string loss, string job)
        {
            DateTime? f = Input.OptionalDate(from, "From");
            DateTime? t = Input.OptionalDate(to, "To");
            switch (kind)
            {
                case "Policies": return App.Reports.Policies(User, status, f, t);
                case "Claims": return App.Reports.Claims(User, status, loss, f, t);
                case "Billing": return App.Reports.Billing(User, status, t);
                case "Aging": return App.Reports.Aging(User, t ?? App.Clock.Today);
                case "Jobs": return App.Reports.Jobs(User, job);
                default: throw new ValidationException(new string[] { "Choose a report." });
            }
        }

        protected override void Act(string action)
        {
            if (action == "run")
            {
                Redirect(Url("r", Value("rkind"), "st", Value("rstatus"), "from", Value("rfrom"), "to", Value("rto"), "loss", Value("rloss"), "job", Value("rjob")));
            }
            else if (action == "csv")
            {
                ReportTable table = Build(Value("rkind"), Value("rstatus"), Value("rfrom"), Value("rto"), Value("rloss"), Value("rjob"));
                string name = "report-" + Text.Fmt(App.Clock.Today) + ".csv";
                FileResponse.Send(name, "text/csv; charset=utf-8", new UTF8Encoding(false).GetBytes(table.ToCsv()));
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            string kind = Param("r");
            sb.Append(FieldSet("Choose a report",
                Choice("Report", "rkind", Kinds, V("rkind", kind), false)
                + TextBox("Status (blank for any)", "rstatus", V("rstatus", Param("st")), 14)
                + TextBox("From (yyyy-mm-dd)", "rfrom", V("rfrom", Param("from")), 10)
                + TextBox("To / as-of / due before (yyyy-mm-dd)", "rto", V("rto", Param("to")), 10)
                + TextBox("Loss type (claims)", "rloss", V("rloss", Param("loss")), 14)
                + TextBox("Job name (jobs)", "rjob", V("rjob", Param("job")), 20)
                + Button("run", "Show report") + " " + Button("csv", "Download CSV")));
            if (Text.IsBlank(kind)) return;
            ReportTable table = Build(kind, Param("st"), Param("from"), Param("to"), Param("loss"), Param("job"));
            sb.Append("<p>").Append(Html.Enc(table.Title + " - generated " + table.GeneratedAt.ToString("yyyy-MM-dd HH:mm") + " - " + table.Filter)).Append("</p>");
            if (table.Truncated) sb.Append(Html.Notice("The report was cut at the row limit. Narrow the filter to see everything.", false));
            string[] head = table.Header.ToArray();
            HtmlTable t = new HtmlTable("No rows match this filter.", head);
            foreach (IList<string> row in table.Rows)
            {
                object[] cells = new object[row.Count];
                for (int i = 0; i < cells.Length; i++) cells[i] = row[i];
                t.Add(cells);
            }
            sb.Append(t.ToString());
        }
    }
}
