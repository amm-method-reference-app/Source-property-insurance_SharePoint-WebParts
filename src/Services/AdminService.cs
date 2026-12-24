// Administration: users and roles, configuration and lookups, job/error/audit log views, system information.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    public sealed class UserView
    {
        public AppUser User;
        public List<string> Roles = new List<string>();
        public bool Locked;
    }

    public sealed class SystemInfo
    {
        public string Datastore;
        public bool Reachable;
        public string Problem;
        public string Version;
        public DateTime Now;
        public int Tables;
        public int Users;
    }

    public sealed class AdminService : ServiceBase
    {
        public const string ProductVersion = "1.0.0-demo";

        public AdminService(IStore store, IClock clock, AuditService audit) : base(store, clock, audit) { }

        public List<UserView> Users(Principal caller)
        {
            Authorization.Require(caller, Roles.Admin);
            List<UserView> list = new List<UserView>();
            foreach (AppUser u in Store.Find<AppUser>(new Query().Asc("LoginName")))
            {
                UserView v = new UserView();
                v.User = u;
                foreach (UserRole r in Store.Find<UserRole>(new Query().Eq("UserId", u.Id).Asc("Role"))) v.Roles.Add(r.Role);
                Credential c = Store.First<Credential>(new Query().Eq("UserId", u.Id));
                v.Locked = c != null && c.LockedUntil.HasValue && c.LockedUntil.Value > Clock.Now;
                list.Add(v);
            }
            return list;
        }

        public void SetActive(Principal caller, int userId, bool active)
        {
            Authorization.Require(caller, Roles.Admin);
            Store.InTransaction(delegate(IStore s)
            {
                AppUser u = s.Require<AppUser>(userId);
                if (u.Id == caller.UserId && !active) throw new BusinessRuleException("You cannot deactivate your own account");
                if (u.Active == active) return;
                if (!active && IsLastAdmin(s, u.Id)) throw new BusinessRuleException("The last active administrator cannot be deactivated");
                u.Active = active;
                s.Update(u);
            });
            Audit.Record(caller.LoginName, active ? "ActivateUser" : "DeactivateUser", "AppUser", userId, "OK", null);
        }

        private static bool IsLastAdmin(IStore s, int userId)
        {
            if (!s.Exists<UserRole>(new Query().Eq("UserId", userId).Eq("Role", Roles.Admin))) return false;
            int others = 0;
            foreach (UserRole r in s.Find<UserRole>(new Query().Eq("Role", Roles.Admin)))
            {
                if (r.UserId == userId) continue;
                if (s.Exists<AppUser>(new Query().Eq("Id", r.UserId).Eq("Active", true))) others++;
            }
            return others == 0;
        }

        public void SetRoles(Principal caller, int userId, IList<string> roles)
        {
            Authorization.Require(caller, Roles.Admin);
            foreach (string r in roles)
            {
                if (Array.IndexOf(Core.Roles.All, r) < 0) throw new ValidationException(new string[] { "Unknown role " + r });
            }
            Store.InTransaction(delegate(IStore s)
            {
                s.Require<AppUser>(userId);
                if (IsLastAdmin(s, userId) && !roles.Contains(Core.Roles.Admin))
                {
                    throw new BusinessRuleException("The last administrator cannot lose the Admin role");
                }
                foreach (UserRole existing in s.Find<UserRole>(new Query().Eq("UserId", userId))) s.Delete<UserRole>(existing.Id);
                foreach (string r in roles)
                {
                    UserRole ur = new UserRole();
                    ur.UserId = userId;
                    ur.Role = r;
                    s.Insert(ur);
                }
            });
            Audit.Record(caller.LoginName, "SetRoles", "AppUser", userId, "OK", string.Join(",", new List<string>(roles).ToArray()));
        }

        public void Unlock(Principal caller, int userId)
        {
            Authorization.Require(caller, Roles.Admin);
            Store.InTransaction(delegate(IStore s)
            {
                Credential c = s.First<Credential>(new Query().Eq("UserId", userId));
                if (c == null) throw new BusinessRuleException("User has no credential record");
                c.LockedUntil = null;
                c.FailedCount = 0;
                s.Update(c);
            });
            Audit.Record(caller.LoginName, "UnlockUser", "AppUser", userId, "OK", null);
        }

        // ---- configuration and lookups -------------------------------------------------------------------

        public List<ConfigSetting> Settings(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Admin, Roles.Auditor);
            List<ConfigSetting> list = Store.Find<ConfigSetting>(new Query().Asc("Key"));
            foreach (KeyValuePair<string, string> d in Core.Settings.Defaults)
            {
                bool present = false;
                foreach (ConfigSetting c in list)
                {
                    if (c.Key == d.Key) { present = true; break; }
                }
                if (!present)
                {
                    ConfigSetting c = new ConfigSetting();
                    c.Key = d.Key;
                    c.Value = d.Value;
                    c.Description = "Built-in default (not stored)";
                    list.Add(c);
                }
            }
            list.Sort(delegate(ConfigSetting a, ConfigSetting b) { return string.CompareOrdinal(a.Key, b.Key); });
            return list;
        }

        public void SetSetting(Principal caller, string key, string value)
        {
            Authorization.Require(caller, Roles.Admin);
            Validator v = new Validator().Required("Key", key, 40).Required("Value", value, 200);
            v.ThrowIfInvalid();
            string current;
            if (!Core.Settings.Defaults.TryGetValue(key, out current)) throw new ValidationException(new string[] { "Unknown configuration key " + key });
            decimal parsed;
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            bool numericSetting = decimal.TryParse(current, System.Globalization.NumberStyles.Number, inv, out parsed);
            if (numericSetting && (!decimal.TryParse(value, System.Globalization.NumberStyles.Number, inv, out parsed) || parsed < 0m))
            {
                throw new ValidationException(new string[] { "Value for " + key + " must be a non-negative number" });
            }
            if (!numericSetting && !Store.Exists<AppUser>(new Query().Eq("LoginName", value).Eq("Active", true)))
            {
                throw new ValidationException(new string[] { "Value for " + key + " must be an active login name" });
            }
            Store.InTransaction(delegate(IStore s) { new Settings(s).Set(key, value); });
            Audit.Record(caller.LoginName, "SetSetting", "Config", 0, "OK", key + "=" + value);
        }

        public List<LookupValue> Lookups(Principal caller, string category)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            return Store.Find<LookupValue>(new Query().Eq("Category", category).Eq("Active", true).Asc("Label"));
        }

        public void SaveLookup(Principal caller, string category, string code, string label, bool active)
        {
            Authorization.Require(caller, Roles.Admin);
            new Validator().Required("Category", category, 16).Required("Code", code, 16).Required("Label", label, 80).ThrowIfInvalid();
            Store.InTransaction(delegate(IStore s)
            {
                LookupValue lv = s.First<LookupValue>(new Query().Eq("Category", category).Eq("Code", code));
                if (lv == null)
                {
                    lv = new LookupValue();
                    lv.Category = category;
                    lv.Code = code;
                    lv.Label = label;
                    lv.Active = active;
                    s.Insert(lv);
                }
                else
                {
                    lv.Label = label;
                    lv.Active = active;
                    s.Update(lv);
                }
            });
            Audit.Record(caller.LoginName, "SaveLookup", "Config", 0, "OK", category + "/" + code);
        }

        // ---- log views ------------------------------------------------------------------------------------

        public List<JobRun> JobRuns(Principal caller, string jobName, int limit)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Auditor);
            Query q = new Query();
            if (!Text.IsBlank(jobName)) q.Eq("JobName", jobName);
            return Store.Find<JobRun>(q.Desc("StartedOn").Take(SearchLimit(limit)));
        }

        public List<ErrorLog> Errors(Principal caller, int limit)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Auditor, Roles.Admin);
            return Store.Find<ErrorLog>(new Query().Desc("At").Take(SearchLimit(limit)));
        }

        public SystemInfo Info(Principal caller)
        {
            Authorization.RequireAny(caller, Roles.Operator, Roles.Admin, Roles.Auditor);
            SystemInfo i = new SystemInfo();
            i.Datastore = Store.Describe();
            string problem;
            i.Reachable = Store.IsReachable(out problem);
            i.Problem = problem;
            i.Version = ProductVersion;
            i.Now = Clock.Now;
            i.Users = i.Reachable ? Store.Count<AppUser>(new Query()) : 0;
            i.Tables = EntityCatalog.All.Length;
            return i;
        }
    }
}
