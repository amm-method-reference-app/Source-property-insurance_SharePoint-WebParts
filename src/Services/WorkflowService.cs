// Documents (safe synthetic uploads), templates and correspondence, tasks/diaries and notifications.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PropertyInsurance.Core
{
    public sealed class DocumentService : ServiceBase
    {
        private static readonly string[] AllowedExtensions = { ".txt", ".pdf", ".png", ".jpg", ".csv" };
        private static readonly string[] EntityTypes = { "Customer", "Policy", "Claim" };
        private readonly string storageRoot;

        public DocumentService(IStore store, IClock clock, AuditService audit, string storageRoot) : base(store, clock, audit)
        {
            if (Text.IsBlank(storageRoot)) throw new DatastoreException("The document storage folder is not configured");
            this.storageRoot = Path.GetFullPath(storageRoot);
        }

        private static string Sha256(byte[] data)
        {
            byte[] digest = SHA256.Create().ComputeHash(data);
            StringBuilder sb = new StringBuilder();
            foreach (byte b in digest) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Server-generated file name; the client file name is only kept as display text.</summary>
        private string PathFor(string storedName)
        {
            string full = Path.GetFullPath(Path.Combine(storageRoot, storedName));
            if (!full.StartsWith(storageRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new AccessDeniedException("Invalid document path");
            }
            return full;
        }

        public int Upload(Principal caller, string entityType, int entityId, string originalName, string contentType, byte[] data, string category)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing);
            Validator v = new Validator().Required("File name", originalName, 120).Required("Category", category, 20)
                .That(Array.IndexOf(EntityTypes, entityType) >= 0, "Documents attach to a Customer, Policy or Claim")
                .That(data != null && data.Length > 0, "The file is empty")
                .That(data == null || data.Length <= Config.Int("DocumentMaxBytes"), "The file is larger than the allowed size");
            v.ThrowIfInvalid();
            // Keep only the last path segment, then reject anything the file system would not accept before any Path call sees it.
            string flat = originalName.Replace('\\', '/');
            string cleanName = flat.Substring(flat.LastIndexOf('/') + 1);
            if (cleanName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ValidationException(new string[] { "File name has invalid characters" });
            string ext = Path.GetExtension(cleanName).ToLowerInvariant();
            if (cleanName.Length == 0 || Array.IndexOf(AllowedExtensions, ext) < 0)
            {
                throw new ValidationException(new string[] { "File type " + ext + " is not allowed (" + string.Join(", ", AllowedExtensions) + ")" });
            }
            if (entityType == "Customer") Store.Require<Customer>(entityId);
            else if (entityType == "Policy") Store.Require<Policy>(entityId);
            else Store.Require<Claim>(entityId);

            string storedName = Guid.NewGuid().ToString("N") + ext;
            Directory.CreateDirectory(storageRoot);
            string target = PathFor(storedName);
            File.WriteAllBytes(target, data);
            int id;
            try
            {
                id = Store.InTransaction<int>(delegate(IStore s)
                {
                    Document d = new Document();
                    d.EntityType = entityType;
                    d.EntityId = entityId;
                    d.StoredName = storedName;
                    d.OriginalName = cleanName;
                    d.ContentType = Text.Truncate(contentType ?? "application/octet-stream", 60);
                    d.SizeBytes = data.Length;
                    d.Sha256 = Sha256(data);
                    d.Category = category;
                    d.UploadedBy = caller.LoginName;
                    d.UploadedOn = Clock.Now;
                    return s.Insert(d);
                });
            }
            catch
            {
                File.Delete(target);
                throw;
            }
            Audit.Record(caller.LoginName, "UploadDocument", entityType, entityId, "OK", cleanName);
            return id;
        }

        public List<Document> List(Principal caller, string entityType, int entityId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor);
            return Store.Find<Document>(new Query().Eq("EntityType", entityType).Eq("EntityId", entityId).Desc("UploadedOn"));
        }

        /// <summary>Reads the stored bytes and verifies the SHA-256 recorded at upload time.</summary>
        public byte[] Download(Principal caller, int documentId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor);
            Document d = Store.Require<Document>(documentId);
            string path = PathFor(d.StoredName);
            if (!File.Exists(path)) throw new BusinessRuleException("The stored file for document " + documentId + " is missing");
            byte[] data = File.ReadAllBytes(path);
            if (Sha256(data) != d.Sha256) throw new BusinessRuleException("Document " + documentId + " failed its integrity check");
            Audit.Record(caller.LoginName, "ViewDocument", d.EntityType, d.EntityId, "OK", d.OriginalName);
            return data;
        }
    }

    public sealed class CorrespondenceService : ServiceBase
    {
        public CorrespondenceService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public List<Template> Templates(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing);
            return Store.Find<Template>(new Query().Eq("Active", true).Asc("Code"));
        }

        /// <summary>Replaces {Placeholder} tokens with values; unknown tokens are an error rather than being left in the letter.</summary>
        public static string Merge(string text, IDictionary<string, string> values)
        {
            StringBuilder sb = new StringBuilder();
            int i = 0;
            while (i < text.Length)
            {
                int open = text.IndexOf('{', i);
                if (open < 0) { sb.Append(text.Substring(i)); break; }
                int close = text.IndexOf('}', open);
                if (close < 0) throw new ValidationException(new string[] { "Template has an unclosed placeholder" });
                sb.Append(text.Substring(i, open - i));
                string key = text.Substring(open + 1, close - open - 1);
                string value;
                if (!values.TryGetValue(key, out value)) throw new ValidationException(new string[] { "No value for placeholder {" + key + "}" });
                sb.Append(value);
                i = close + 1;
            }
            return sb.ToString();
        }

        public int Generate(Principal caller, string templateCode, string entityType, int entityId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing);
            Template t = Store.First<Template>(new Query().Eq("Code", templateCode ?? string.Empty).Eq("Active", true));
            if (t == null) throw new BusinessRuleException("Unknown or inactive template " + templateCode);
            Dictionary<string, string> values = new Dictionary<string, string>();
            values["Today"] = Text.Fmt(Clock.Today);
            values["Sender"] = caller.DisplayName;
            if (entityType == "Policy")
            {
                Policy p = Store.Require<Policy>(entityId);
                Customer c = Store.Require<Customer>(p.CustomerId);
                values["CustomerName"] = c.FullName;
                values["PolicyNo"] = p.PolicyNo;
                values["Premium"] = Money.Format(p.AnnualPremium);
                values["ExpirationDate"] = Text.Fmt(p.ExpirationDate);
                values["ClaimNo"] = string.Empty;
            }
            else if (entityType == "Claim")
            {
                Claim cl = Store.Require<Claim>(entityId);
                Policy p = Store.Require<Policy>(cl.PolicyId);
                Customer c = Store.Require<Customer>(p.CustomerId);
                values["CustomerName"] = c.FullName;
                values["PolicyNo"] = p.PolicyNo;
                values["ClaimNo"] = cl.ClaimNo;
                values["Premium"] = Money.Format(p.AnnualPremium);
                values["ExpirationDate"] = Text.Fmt(p.ExpirationDate);
            }
            else
            {
                throw new ValidationException(new string[] { "Correspondence is generated for a Policy or Claim" });
            }
            Correspondence letter = new Correspondence();
            letter.EntityType = entityType;
            letter.EntityId = entityId;
            letter.TemplateCode = t.Code;
            letter.Subject = Text.Truncate(Merge(t.Subject, values), 120);
            letter.Body = Text.Truncate(Merge(t.Body, values), 4000);
            letter.CreatedBy = caller.LoginName;
            letter.CreatedOn = Clock.Now;
            int id = Store.InTransaction<int>(delegate(IStore s) { return s.Insert(letter); });
            Audit.Record(caller.LoginName, "Correspondence", entityType, entityId, "OK", templateCode);
            return id;
        }

        public List<Correspondence> For(Principal caller, string entityType, int entityId)
        {
            Authorization.RequireAny(caller, Roles.Agent, Roles.Underwriter, Roles.Adjuster, Roles.ClaimsManager, Roles.Billing, Roles.Auditor);
            return Store.Find<Correspondence>(new Query().Eq("EntityType", entityType).Eq("EntityId", entityId).Desc("CreatedOn"));
        }
    }

    public sealed class TaskService : ServiceBase
    {
        public TaskService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public int Create(Principal caller, string title, string notes, string assignedTo, DateTime due, int priority, bool diary, string entityType, int entityId)
        {
            Validator v = new Validator().Required("Title", title, 120).Optional("Notes", notes, 400).Required("Assigned to", assignedTo, 100)
                .Range("Priority", priority, 1, 3).Date("Due date", due, Clock.Today.AddDays(-1), Clock.Today.AddYears(2));
            v.ThrowIfInvalid();
            if (caller == null) throw new AccessDeniedException("Not signed in");
            if (!Store.Exists<AppUser>(new Query().Eq("LoginName", assignedTo).Eq("Active", true)))
            {
                throw new BusinessRuleException("Unknown or inactive user " + assignedTo);
            }
            int id = Store.InTransaction<int>(delegate(IStore s)
            {
                TaskItem t = new TaskItem();
                t.Title = title;
                t.Notes = notes;
                t.EntityType = entityType ?? string.Empty;
                t.EntityId = entityId;
                t.AssignedTo = assignedTo;
                t.DueDate = due.Date;
                t.Status = Status.Open;
                t.Priority = priority;
                t.IsDiary = diary;
                t.CreatedBy = caller.LoginName;
                t.CreatedOn = Clock.Now;
                int tid = s.Insert(t);
                if (assignedTo != caller.LoginName)
                {
                    Notification n = new Notification();
                    n.UserLogin = assignedTo;
                    n.Message = "New " + (diary ? "diary entry" : "task") + ": " + Text.Truncate(title, 100);
                    n.EntityType = "Task";
                    n.EntityId = tid;
                    n.CreatedOn = Clock.Now;
                    s.Insert(n);
                }
                return tid;
            });
            Audit.Record(caller.LoginName, "CreateTask", "Task", id, "OK", assignedTo);
            return id;
        }

        /// <summary>Own tasks only; managers and admins can list any user's tasks.</summary>
        public List<TaskItem> ForUser(Principal caller, string login, bool includeDone)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            if (login != caller.LoginName) Authorization.RequireAny(caller, Roles.ClaimsManager, Roles.Underwriter);
            Query q = new Query().Eq("AssignedTo", login);
            if (!includeDone) q.Ne("Status", Status.Done);
            return Store.Find<TaskItem>(q.Asc("DueDate").Take(SearchLimit(0)));
        }

        public void Complete(Principal caller, int taskId)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            Store.InTransaction(delegate(IStore s)
            {
                TaskItem t = s.Require<TaskItem>(taskId);
                if (t.AssignedTo != caller.LoginName && !caller.IsInRole(Roles.ClaimsManager) && !caller.IsInRole(Roles.Admin))
                {
                    throw new AccessDeniedException("Only the assignee or a manager can complete this task");
                }
                if (t.Status == Status.Done) throw new BusinessRuleException("Task is already done");
                t.Status = Status.Done;
                t.CompletedOn = Clock.Now;
                s.Update(t);
            });
            Audit.Record(caller.LoginName, "CompleteTask", "Task", taskId, "OK", null);
        }

        public List<Notification> Notifications(Principal caller, bool unreadOnly)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            Query q = new Query().Eq("UserLogin", caller.LoginName);
            if (unreadOnly) q.Eq("IsRead", false);
            return Store.Find<Notification>(q.Desc("CreatedOn").Take(100));
        }

        public void MarkRead(Principal caller, int notificationId)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            Store.InTransaction(delegate(IStore s)
            {
                Notification n = s.Require<Notification>(notificationId);
                if (n.UserLogin != caller.LoginName) throw new AccessDeniedException("This notification belongs to another user");
                if (n.IsRead) return;
                n.IsRead = true;
                s.Update(n);
            });
        }
    }
}
