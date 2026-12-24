// Documents (upload, list, download) and shared helpers for sending files. Downloads are always sent as attachments
// with a neutral content type and a sanitised file name; the stored name never comes from the client.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    internal static class FileResponse
    {
        /// <summary>Keeps letters, digits, dot, dash and underscore so the header cannot be split or confused.</summary>
        public static string SafeName(string name)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in name ?? string.Empty)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }
            string s = sb.ToString();
            if (s.Length == 0 || s[0] == '.') s = "file" + s;
            return s.Length > 80 ? s.Substring(s.Length - 80) : s;
        }

        /// <summary>Replaces the page response with a file and ends the request (nothing else may be written before it).</summary>
        public static void Send(string fileName, string contentType, byte[] data)
        {
            HttpResponse r = HttpContext.Current.Response;
            r.Clear();
            r.ContentType = contentType;
            r.AddHeader("Content-Disposition", "attachment; filename=\"" + SafeName(fileName) + "\"");
            r.AddHeader("X-Content-Type-Options", "nosniff");
            r.Cache.SetCacheability(HttpCacheability.NoCache);
            r.Cache.SetNoStore();
            r.BinaryWrite(data);
            r.Flush();
            r.End();
        }
    }

    /// <summary>Turns "Policy" + a business number into the record id, using the services so access rules apply.</summary>
    internal static class EntityRef
    {
        public static readonly string[] Types = { "Customer", "Policy", "Claim" };
        public static readonly string[] LetterTypes = { "Policy", "Claim" };

        public static int Resolve(AppServices app, Principal user, string type, string number)
        {
            if (Text.IsBlank(number)) throw new ValidationException(new string[] { "Enter the " + (type ?? "record").ToLowerInvariant() + " number." });
            if (type == "Customer")
            {
                foreach (Customer c in app.Customers.Search(user, string.Empty, string.Empty, number, 10)) if (c.CustomerNo == number) return c.Id;
            }
            else if (type == "Policy")
            {
                foreach (Policy p in app.Policies.Search(user, number, string.Empty, 0, null, 10)) if (p.PolicyNo == number) return p.Id;
            }
            else if (type == "Claim")
            {
                foreach (Claim c in app.Claims.Search(user, number, string.Empty, string.Empty, 0, 10)) if (c.ClaimNo == number) return c.Id;
            }
            else
            {
                throw new ValidationException(new string[] { "Choose Customer, Policy or Claim." });
            }
            throw new ValidationException(new string[] { type + " " + number + " was not found." });
        }
    }

    public sealed class DocumentsPart : PiPart
    {
        private static readonly string[] Categories = { "Application", "Correspondence", "Photo", "Invoice", "Claim", "Other" };

        protected override string AreaKey { get { return "documents"; } }
        protected override string Heading { get { return "Documents"; } }

        // The page form must be multipart for the file box; ASP.NET still parses the other fields normally.
        protected override void OnPreRender(EventArgs e)
        {
            base.OnPreRender(e);
            if (IsActive && Page != null && Page.Form != null) Page.Form.Enctype = "multipart/form-data";
        }

        protected override void HandleGet()
        {
            int id = ParamInt("dl");
            if (id == 0) return;
            byte[] data = App.Documents.Download(User, id);
            Document d = App.Store.Require<Document>(id);
            FileResponse.Send(d.OriginalName, "application/octet-stream", data);
        }

        protected override void Act(string action)
        {
            if (action == "show")
            {
                Redirect(Url("type", Value("etype"), "no", Value("eno")));
            }
            else if (action == "upload")
            {
                string type = Param("type");
                int entityId = EntityRef.Resolve(App, User, type, Param("no"));
                HttpPostedFile file = Ctx.Request.Files[Field("file")];
                if (file == null || file.ContentLength == 0) throw new ValidationException(new string[] { "Choose a file to upload." });
                int max = new Settings(App.Store).Int("DocumentMaxBytes");
                if (file.ContentLength > max) throw new ValidationException(new string[] { "The file is larger than the allowed " + max + " bytes." });
                byte[] data = new byte[file.ContentLength];
                int read = 0;
                while (read < data.Length)
                {
                    int n = file.InputStream.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read != data.Length) throw new ValidationException(new string[] { "The upload was cut short. Try again." });
                App.Documents.Upload(User, type, entityId, file.FileName, file.ContentType, data, Value("cat"));
                Ok("Document uploaded.");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            string type = Param("type");
            string no = Param("no");
            sb.Append(FieldSet("Find a record", Choice("Attach to", "etype", EntityRef.Types, type, false) + TextBox("Number", "eno", no, 24) + Button("show", "Show documents")));
            if (Text.IsBlank(type) || Text.IsBlank(no)) return;

            int entityId = EntityRef.Resolve(App, User, type, no);
            sb.Append(Html.Heading(type + " " + no));
            HtmlTable t = new HtmlTable("No documents are stored for this record.", "Uploaded", "File", "Category", "Bytes", "SHA-256 (start)", "By", "Download");
            foreach (Document d in App.Documents.List(User, type, entityId))
            {
                t.Add(d.UploadedOn, d.OriginalName, d.Category, d.SizeBytes, d.Sha256.Substring(0, 12), d.UploadedBy, Link("Download", "dl", d.Id.ToString()));
            }
            sb.Append(t.ToString());
            if (!Can(Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing)) return;
            sb.Append(FieldSet("Upload a document",
                "<div class=\"pi-f\"><label for=\"" + Html.Enc(ClientID + "_file") + "\">File (.txt .pdf .png .jpg .csv)</label><input type=\"file\" id=\""
                + Html.Enc(ClientID + "_file") + "\" name=\"" + Html.Enc(Field("file")) + "\" /></div>"
                + Choice("Category", "cat", Categories, V("cat", "Other"), false) + Button("upload", "Upload")));
        }
    }

    public sealed class CorrespondencePart : PiPart
    {
        protected override string AreaKey { get { return "workflow"; } }
        protected override string Heading { get { return "Letters"; } }

        protected override void Act(string action)
        {
            if (action == "show")
            {
                Redirect(Url("ltype", Value("ltype"), "lno", Value("lno")));
            }
            else if (action == "generate")
            {
                int id = EntityRef.Resolve(App, User, Param("ltype"), Param("lno"));
                App.Correspondence.Generate(User, Value("tcode"), Param("ltype"), id);
                Ok("Letter generated from template " + Value("tcode") + ".");
            }
        }

        protected override void Draw(StringBuilder sb)
        {
            string type = Param("ltype");
            string no = Param("lno");
            sb.Append(FieldSet("Letters for a policy or claim", Choice("Record type", "ltype", EntityRef.LetterTypes, type, false) + TextBox("Number", "lno", no, 24)
                + Button("show", "Show letters")));
            if (Text.IsBlank(type) || Text.IsBlank(no)) return;

            int entityId = EntityRef.Resolve(App, User, type, no);
            if (Can(Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing))
            {
                List<string> codes = new List<string>();
                foreach (Template t in App.Correspondence.Templates(User)) codes.Add(t.Code);
                sb.Append(FieldSet("Generate a letter", Choice("Template", "tcode", codes, V("tcode", ""), false) + Button("generate", "Generate")));
            }
            int shown = 0;
            HtmlTable table = new HtmlTable("No letters have been generated for this record.", "Created", "Template", "Subject", "By");
            StringBuilder bodies = new StringBuilder();
            foreach (Correspondence c in App.Correspondence.For(User, type, entityId))
            {
                table.Add(c.CreatedOn, c.TemplateCode, c.Subject, c.CreatedBy);
                if (shown++ < 3)
                {
                    bodies.Append("<h4 class=\"pi-h\">").Append(Html.Enc(c.Subject)).Append("</h4><pre class=\"pi-letter\">").Append(Html.Enc(c.Body)).Append("</pre>");
                }
            }
            sb.Append(table.ToString());
            sb.Append(bodies.ToString());
        }
    }
}
