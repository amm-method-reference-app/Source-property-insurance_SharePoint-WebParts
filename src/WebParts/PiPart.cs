// Base class for every Property Insurance web part. A part draws only on its own page area (?area=name), validates the
// session on each request, accepts changes only from a POST that carries a valid one-time nonce, and turns exceptions into
// safe messages. Business rules and authorization stay in the services; the checks here only decide what to show.
using System;
using System.Collections.Generic;
using System.Text;
using System.Web;
using System.Web.UI;
using System.Web.UI.WebControls.WebParts;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class AreaInfo
    {
        public readonly string Key;
        public readonly string Label;
        public readonly string[] Roles;

        public AreaInfo(string key, string label, params string[] roles)
        {
            Key = key;
            Label = label;
            Roles = roles;
        }

        public bool VisibleTo(Principal user)
        {
            if (user == null) return false;
            if (Roles.Length == 0 || user.IsInRole(PropertyInsurance.Core.Roles.Admin)) return true;
            foreach (string r in Roles) if (user.IsInRole(r)) return true;
            return false;
        }
    }

    public static class Areas
    {
        public static readonly AreaInfo[] All = new AreaInfo[]
        {
            new AreaInfo("home", "Dashboard"),
            new AreaInfo("customers", "Customers", Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor),
            new AreaInfo("policies", "Policies", Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Reinsurance, Roles.Auditor),
            new AreaInfo("claims", "Claims", Roles.Adjuster, Roles.ClaimsManager, Roles.Underwriter, Roles.Reinsurance, Roles.Auditor),
            new AreaInfo("underwriting", "Underwriting", Roles.Underwriter, Roles.Agent, Roles.Auditor),
            new AreaInfo("billing", "Billing", Roles.Billing, Roles.Agent, Roles.Underwriter, Roles.Auditor),
            new AreaInfo("reinsurance", "Reinsurance", Roles.Reinsurance, Roles.Underwriter, Roles.Auditor),
            new AreaInfo("documents", "Documents", Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor),
            new AreaInfo("workflow", "Tasks and letters"),
            new AreaInfo("reports", "Reports", Roles.Underwriter, Roles.Agent, Roles.Billing, Roles.Reinsurance, Roles.Auditor, Roles.Adjuster, Roles.ClaimsManager, Roles.Operator),
            new AreaInfo("admin", "Administration", Roles.Admin, Roles.Auditor),
            new AreaInfo("operations", "Operations", Roles.Operator, Roles.Auditor)
        };

        public static AreaInfo Find(string key)
        {
            foreach (AreaInfo a in All) if (a.Key == key) return a;
            return null;
        }
    }

    public abstract class PiPart : WebPart
    {
        private readonly StringBuilder notices = new StringBuilder();
        private string area;

        protected Principal User;
        protected bool ActionRan;

        /// <summary>Row-level buttons carry their record id as "action:id"; the id arrives here, so no id field repeats in the page form.</summary>
        protected string ActionArg = string.Empty;

        protected int ArgInt(string what)
        {
            return Input.Int(ActionArg, what);
        }

        protected PiPart()
        {
            ChromeType = PartChromeType.None;
        }

        /// <summary>Page area this part belongs to; "*" means every page (navigation and sign-in).</summary>
        protected abstract string AreaKey { get; }
        protected abstract string Heading { get; }
        protected virtual bool AllowAnonymous { get { return false; } }
        protected abstract void Draw(StringBuilder sb);
        protected virtual void Act(string action) { }
        protected virtual void HandleGet() { }

        protected static HttpContext Ctx { get { return HttpContext.Current; } }
        protected AppServices App { get { return WebContext.Services(); } }

        protected bool IsActive
        {
            get { return AreaKey == "*" || string.Equals(CurrentArea, AreaKey, StringComparison.Ordinal); }
        }

        protected string CurrentArea
        {
            get
            {
                if (area == null)
                {
                    string a = Ctx.Request.QueryString["area"];
                    area = Areas.Find(a ?? string.Empty) == null ? "home" : a;
                }
                return area;
            }
        }

        // ---- request handling ---------------------------------------------------------------------------------

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!IsActive) return;
            try
            {
                User = WebContext.CurrentUser();
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }
            if (Ctx.Request.HttpMethod == "GET" && User != null)
            {
                try { HandleGet(); }
                catch (System.Threading.ThreadAbortException) { throw; }
                catch (Exception ex) { Fail(ex); }
            }
            else if (Ctx.Request.HttpMethod == "POST" && Ctx.Request.Form[Field("do")] != null)
            {
                RunAction();
            }
        }

        private void RunAction()
        {
            string action = Ctx.Request.Form[Field("do")];
            int colon = action.IndexOf(':');
            if (colon > 0)
            {
                ActionArg = action.Substring(colon + 1);
                action = action.Substring(0, colon);
            }
            string nonce = Ctx.Request.Form[Field("nonce")];
            if (!FormGuard.Consume(WebContext.NonceBinding(), nonce))
            {
                Error("This form was already submitted or has expired. Check the current data and try again.");
                return;
            }
            ActionRan = true;
            try
            {
                Act(action);
            }
            catch (System.Threading.ThreadAbortException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            try { User = WebContext.CurrentUser(); }
            catch (Exception ex) { Fail(ex); }
        }

        protected void Ok(string message) { notices.Append(Html.Notice(message, true)); }
        protected void Error(string message) { notices.Append(Html.Notice(message, false)); }
        protected void Fail(Exception ex) { Error(WebContext.Describe(ex, GetType().Name, User)); }

        // ---- rendering ----------------------------------------------------------------------------------------

        protected override void RenderContents(HtmlTextWriter writer)
        {
            if (!IsActive) return;
            try { User = WebContext.CurrentUser(); }
            catch (Exception ex) { Fail(ex); }
            StringBuilder sb = new StringBuilder();
            sb.Append("<div class=\"pi-part\" id=\"").Append(Html.Enc(ClientID)).Append("\">");
            sb.Append(Html.Heading(Heading));
            sb.Append(notices.ToString());
            if (User == null && !AllowAnonymous)
            {
                sb.Append("<p>Please sign in to use this page.</p>");
            }
            else
            {
                try
                {
                    Draw(sb);
                    sb.Append("<input type=\"hidden\" name=\"").Append(Html.Enc(Field("nonce"))).Append("\" value=\"")
                      .Append(Html.Enc(FormGuard.Issue(WebContext.NonceBinding()))).Append("\" />");
                }
                catch (Exception ex)
                {
                    sb.Append(Html.Notice(WebContext.Describe(ex, GetType().Name, User), false));
                }
            }
            sb.Append("</div>");
            writer.Write(sb.ToString());
        }

        // ---- form helpers (inputs are named by this part's UniqueID so several parts can share the page form) ----

        protected string Field(string name) { return UniqueID + "$" + name; }
        protected string Value(string name)
        {
            return Input.Trim(Ctx.Request.Form[Field(name)]);
        }
        protected bool Checked(string name) { return Ctx.Request.Form[Field(name)] != null; }
        protected string Param(string name)
        {
            string v = Ctx.Request.QueryString[name];
            return v == null || v.Length > 60 ? string.Empty : v.Trim();
        }
        protected int ParamInt(string name)
        {
            int v;
            return int.TryParse(Param(name), out v) && v > 0 ? v : 0;
        }

        /// <summary>Post-redirect-get: search forms post, then the browser is sent to a bookmarkable GET address.</summary>
        protected void Redirect(string url)
        {
            Ctx.Response.Redirect(url, false);
            Ctx.ApplicationInstance.CompleteRequest();
        }

        protected string Raw(string name) { return Ctx.Request.Form[Field(name)] ?? string.Empty; }

        protected string Url(params string[] keyValues)
        {
            return AreaUrl(AreaKey == "*" ? CurrentArea : AreaKey, keyValues);
        }

        protected static string AreaUrl(string areaKey, params string[] keyValues)
        {
            StringBuilder sb = new StringBuilder(Ctx.Request.Path).Append("?area=").Append(HttpUtility.UrlEncode(areaKey));
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
            {
                if (keyValues[i + 1] == null || keyValues[i + 1].Length == 0) continue;
                sb.Append('&').Append(HttpUtility.UrlEncode(keyValues[i])).Append('=').Append(HttpUtility.UrlEncode(keyValues[i + 1]));
            }
            return sb.ToString();
        }

        protected SafeHtml Link(string text, params string[] keyValues) { return Html.Link(text, Url(keyValues)); }

        private string Id(string name) { return ClientID + "_" + name; }

        protected string TextBox(string label, string name, string value, int maxLength)
        {
            return "<div class=\"pi-f\"><label for=\"" + Html.Enc(Id(name)) + "\">" + Html.Enc(label) + "</label><input type=\"text\" id=\"" + Html.Enc(Id(name))
                + "\" name=\"" + Html.Enc(Field(name)) + "\" value=\"" + Html.Enc(value) + "\" maxlength=\"" + maxLength + "\" /></div>";
        }

        protected string Secret(string label, string name)
        {
            return "<div class=\"pi-f\"><label for=\"" + Html.Enc(Id(name)) + "\">" + Html.Enc(label) + "</label><input type=\"password\" id=\"" + Html.Enc(Id(name))
                + "\" name=\"" + Html.Enc(Field(name)) + "\" maxlength=\"100\" autocomplete=\"off\" /></div>";
        }

        protected string TextArea(string label, string name, string value, int maxLength)
        {
            return "<div class=\"pi-f\"><label for=\"" + Html.Enc(Id(name)) + "\">" + Html.Enc(label) + "</label><textarea rows=\"3\" cols=\"40\" id=\"" + Html.Enc(Id(name))
                + "\" name=\"" + Html.Enc(Field(name)) + "\" maxlength=\"" + maxLength + "\">" + Html.Enc(value) + "</textarea></div>";
        }

        protected string Choice(string label, string name, IEnumerable<string> options, string selected, bool allowBlank)
        {
            StringBuilder sb = new StringBuilder("<div class=\"pi-f\"><label for=\"" + Html.Enc(Id(name)) + "\">" + Html.Enc(label) + "</label><select id=\""
                + Html.Enc(Id(name)) + "\" name=\"" + Html.Enc(Field(name)) + "\">");
            if (allowBlank) sb.Append("<option value=\"\">(any)</option>");
            foreach (string o in options)
            {
                sb.Append("<option value=\"").Append(Html.Enc(o)).Append("\"").Append(o == selected ? " selected=\"selected\"" : "").Append(">").Append(Html.Enc(o)).Append("</option>");
            }
            return sb.Append("</select></div>").ToString();
        }

        protected string Check(string label, string name, bool isChecked)
        {
            return "<div class=\"pi-f\"><label><input type=\"checkbox\" name=\"" + Html.Enc(Field(name)) + "\" value=\"1\"" + (isChecked ? " checked=\"checked\"" : "")
                + " /> " + Html.Enc(label) + "</label></div>";
        }

        /// <summary>Only decides what to draw. The services re-check every role.</summary>
        protected bool Can(params string[] roles)
        {
            if (User == null) return false;
            if (User.IsInRole(PropertyInsurance.Core.Roles.Admin)) return true;
            foreach (string r in roles) if (User.IsInRole(r)) return true;
            return false;
        }

        /// <summary>After a rejected submit the form shows what the user typed; otherwise the stored value.</summary>
        protected string V(string name, string stored)
        {
            if (ActionRan && Ctx.Request.Form[Field(name)] != null) return Value(name);
            return stored ?? string.Empty;
        }

        protected string HiddenField(string name, string value)
        {
            return "<input type=\"hidden\" name=\"" + Html.Enc(Field(name)) + "\" value=\"" + Html.Enc(value) + "\" />";
        }

        protected string Button(string action, string caption)
        {
            return "<button type=\"submit\" name=\"" + Html.Enc(Field("do")) + "\" value=\"" + Html.Enc(action) + "\">" + Html.Enc(caption) + "</button>";
        }

        protected string Button(string action, string caption, int recordId)
        {
            return Button(action + ":" + recordId, caption);
        }

        /// <summary>The record id of the page (?id=). It stays in the form's address, so posts carry it without a hidden field.</summary>
        protected int PageId
        {
            get
            {
                int id = ParamInt("id");
                if (id == 0) throw new ValidationException(new string[] { "No record is selected." });
                return id;
            }
        }

        protected string FieldSet(string legend, string body)
        {
            return "<fieldset class=\"pi-fs\"><legend>" + Html.Enc(legend) + "</legend>" + body + "</fieldset>";
        }

        protected static string Join(IEnumerable<string> items)
        {
            return string.Join(", ", new List<string>(items).ToArray());
        }
    }
}


