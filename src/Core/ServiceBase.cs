// Shared service plumbing: base class, business settings with defaults, numbering, audit and error logging.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PropertyInsurance.Core
{
    /// <summary>Business settings read from the ConfigSetting table, falling back to documented defaults.</summary>
    public sealed class Settings
    {
        private readonly IStore store;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>();

        static Settings()
        {
            Defaults["BaseRatePer1000"] = "2.50";
            Defaults["ReferralReplacementValue"] = "1000000";
            Defaults["ReferralRiskScore"] = "40";
            Defaults["ClaimPaymentApprovalThreshold"] = "5000";
            Defaults["RefundApprovalThreshold"] = "1000";
            Defaults["FraudReviewScore"] = "60";
            Defaults["RenewalLeadDays"] = "60";
            Defaults["InvoiceGraceDays"] = "15";
            Defaults["DefaultInitialReserve"] = "2500";
            Defaults["MinimumOpenReserve"] = "1000";
            Defaults["AgentCommissionRate"] = "0.15";
            Defaults["SearchResultLimit"] = "200";
            Defaults["ReportRowLimit"] = "5000";
            Defaults["ReinstatementWindowDays"] = "30";
            Defaults["DocumentMaxBytes"] = "5242880";
            Defaults["OverdueTaskAssignee"] = "billing1";
        }

        public Settings(IStore store) { this.store = store; }

        public string Text(string key)
        {
            ConfigSetting row = store.First<ConfigSetting>(new Query().Eq("Key", key));
            if (row != null) return row.Value;
            string d;
            if (Defaults.TryGetValue(key, out d)) return d;
            throw new DatastoreException("Unknown configuration key " + key);
        }

        public decimal Decimal(string key)
        {
            return decimal.Parse(Text(key), NumberStyles.Number, CultureInfo.InvariantCulture);
        }

        public int Int(string key)
        {
            return int.Parse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        public void Set(string key, string value)
        {
            ConfigSetting row = store.First<ConfigSetting>(new Query().Eq("Key", key));
            if (row == null)
            {
                if (!Defaults.ContainsKey(key)) throw new ValidationException(new string[] { "Unknown configuration key " + key });
                row = new ConfigSetting();
                row.Key = key;
                row.Value = value;
                row.Description = "Set by administrator";
                store.Insert(row);
            }
            else
            {
                row.Value = value;
                store.Update(row);
            }
        }
    }

    /// <summary>Gap-free-enough numbering: each sequence row is read and bumped under optimistic version checks.</summary>
    public static class Numbering
    {
        public static string Next(IStore store, string name, string prefix, int width)
        {
            int value = 0;
            store.InTransaction(delegate(IStore s)
            {
                Sequence seq = s.First<Sequence>(new Query().Eq("Name", name));
                if (seq == null)
                {
                    seq = new Sequence();
                    seq.Name = name;
                    seq.NextValue = 1;
                    s.Insert(seq);
                }
                value = seq.NextValue;
                seq.NextValue = value + 1;
                s.Update(seq);
            });
            return prefix + value.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
        }
    }

    public sealed class AuditService
    {
        private readonly IStore store;
        private readonly IClock clock;

        public AuditService(IStore store, IClock clock)
        {
            this.store = store;
            this.clock = clock;
        }

        /// <summary>Records an audit row. Passwords and tokens must never be passed in detail.</summary>
        public void Record(string userLogin, string action, string entityType, int entityId, string outcome, string detail)
        {
            AuditEntry e = new AuditEntry();
            e.At = clock.Now;
            e.UserLogin = Text.Truncate(userLogin ?? "(anonymous)", 100);
            e.Action = Text.Truncate(action, 40);
            e.EntityType = Text.Truncate(entityType, 16);
            e.EntityId = entityId;
            e.Outcome = Text.Truncate(outcome, 10);
            e.Detail = Text.Truncate(detail ?? string.Empty, 400);
            e.Correlation = Guid.NewGuid().ToString();
            store.Insert(e);
        }

        public List<AuditEntry> Search(Principal caller, DateTime from, DateTime to, string userLogin, string action, int limit)
        {
            Authorization.Require(caller, Roles.Auditor);
            Query q = new Query().Ge("At", from).Lt("At", to.AddDays(1));
            if (!Text.IsBlank(userLogin)) q.Eq("UserLogin", userLogin.Trim());
            if (!Text.IsBlank(action)) q.Eq("Action", action.Trim());
            q.Desc("At").Take(Math.Min(Math.Max(limit, 1), 1000));
            return store.Find<AuditEntry>(q);
        }
    }

    public sealed class ErrorLogService
    {
        private readonly IStore store;
        private readonly IClock clock;

        public ErrorLogService(IStore store, IClock clock)
        {
            this.store = store;
            this.clock = clock;
        }

        public void Log(string source, string message, string userLogin, string correlation)
        {
            ErrorLog row = new ErrorLog();
            row.At = clock.Now;
            row.Source = Text.Truncate(source, 40);
            row.Message = Text.Truncate(message, 400);
            row.UserLogin = Text.Truncate(userLogin ?? string.Empty, 100);
            row.Correlation = Text.Truncate(correlation ?? Guid.NewGuid().ToString(), 36);
            store.Insert(row);
        }
    }

    /// <summary>Base for services: every service receives its store, clock and audit trail from the composition root.</summary>
    public abstract class ServiceBase
    {
        protected readonly IStore Store;
        protected readonly IClock Clock;
        protected readonly AuditService Audit;
        protected readonly Settings Config;

        protected ServiceBase(IStore store, IClock clock, AuditService audit)
        {
            Store = store;
            Clock = clock;
            Audit = audit;
            Config = new Settings(store);
        }

        protected int SearchLimit(int requested)
        {
            int max = Config.Int("SearchResultLimit");
            if (requested <= 0) return max;
            return Math.Min(requested, max);
        }

        protected static string Who(Principal caller)
        {
            return caller == null ? "(anonymous)" : caller.LoginName;
        }
    }
}
