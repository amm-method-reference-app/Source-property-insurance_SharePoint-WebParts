// Composition root: builds one set of services over one store. The web parts, the timer job, the
// command-line batch runner, the seed tool and the tests all go through this class, so they share rules.
using System;
using System.Configuration;

namespace PropertyInsurance.Core
{
    public sealed class AppServices
    {
        public readonly IStore Store;
        public readonly IClock Clock;
        public readonly AuditService Audit;
        public readonly ErrorLogService Errors;
        public readonly SecurityOptions SecurityOptions;
        public readonly AuthService Auth;
        public readonly CustomerService Customers;
        public readonly UnderwritingService Underwriting;
        public readonly BillingService Billing;
        public readonly ReinsuranceService Reinsurance;
        public readonly PolicyService Policies;
        public readonly ClaimService Claims;
        public readonly DocumentService Documents;
        public readonly CorrespondenceService Correspondence;
        public readonly TaskService Tasks;
        public readonly ReportService Reports;
        public readonly DashboardService Dashboard;
        public readonly AdminService Admin;
        public readonly BatchRunner Batch;

        public AppServices(IStore store, IClock clock, SecurityOptions options, string documentFolder)
        {
            Store = store;
            Clock = clock;
            SecurityOptions = options;
            Audit = new AuditService(store, clock);
            Errors = new ErrorLogService(store, clock);
            Auth = new AuthService(store, options, clock, Audit);
            Customers = new CustomerService(store, clock, Audit);
            Underwriting = new UnderwritingService(store, clock, Audit);
            Billing = new BillingService(store, clock, Audit);
            Reinsurance = new ReinsuranceService(store, clock, Audit);
            Policies = new PolicyService(store, clock, Audit, Billing, Reinsurance);
            Claims = new ClaimService(store, clock, Audit, Reinsurance);
            Documents = new DocumentService(store, clock, Audit, documentFolder);
            Correspondence = new CorrespondenceService(store, clock, Audit);
            Tasks = new TaskService(store, clock, Audit);
            Reports = new ReportService(store, clock, Audit);
            Dashboard = new DashboardService(store, clock, Audit);
            Admin = new AdminService(store, clock, Audit);
            Batch = new BatchRunner(this);
        }

        /// <summary>
        /// Builds services from application configuration (web.config in SharePoint, PropertyInsurance.Batch.exe.config
        /// for the runner). Keys are documented in config/appSettings.template.config; no credentials are committed.
        /// </summary>
        public static AppServices FromConfiguration()
        {
            ConnectionStringSettings cs = ConfigurationManager.ConnectionStrings["PropertyInsurance"];
            return Build(cs == null ? null : cs.ConnectionString, ConfigurationManager.AppSettings);
        }

        /// <summary>
        /// Builds services from a named configuration file. The SharePoint timer process does not see the web
        /// application's web.config, so the timer job points at a file (the same shape as the Batch exe config).
        /// </summary>
        public static AppServices FromConfigFile(string path)
        {
            if (Text.IsBlank(path) || !System.IO.File.Exists(path))
            {
                throw new DatastoreException("Configuration file not found: " + path);
            }
            ExeConfigurationFileMap map = new ExeConfigurationFileMap();
            map.ExeConfigFilename = path;
            Configuration cfg = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
            ConnectionStringSettings cs = cfg.ConnectionStrings.ConnectionStrings["PropertyInsurance"];
            System.Collections.Specialized.NameValueCollection settings = new System.Collections.Specialized.NameValueCollection();
            foreach (KeyValueConfigurationElement e in cfg.AppSettings.Settings) settings[e.Key] = e.Value;
            return Build(cs == null ? null : cs.ConnectionString, settings);
        }

        public static AppServices Build(string connectionString, System.Collections.Specialized.NameValueCollection settings)
        {
            if (Text.IsBlank(connectionString))
            {
                throw new DatastoreException("Connection string 'PropertyInsurance' is not configured; see config/connectionStrings.template.config");
            }
            SecurityOptions o = new SecurityOptions();
            o.Iterations = IntSetting(settings, "PI.PasswordIterations", o.Iterations);
            o.MaxFailedLogins = IntSetting(settings, "PI.MaxFailedLogins", o.MaxFailedLogins);
            o.LockoutMinutes = IntSetting(settings, "PI.LockoutMinutes", o.LockoutMinutes);
            o.SessionMinutes = IntSetting(settings, "PI.SessionMinutes", o.SessionMinutes);
            o.MinPasswordLength = IntSetting(settings, "PI.MinPasswordLength", o.MinPasswordLength);
            string folder = settings["PI.DocumentFolder"];
            if (Text.IsBlank(folder)) throw new DatastoreException("PI.DocumentFolder is not configured");
            return new AppServices(new SqlStore(connectionString), new SystemClock(), o, folder);
        }

        private static int IntSetting(System.Collections.Specialized.NameValueCollection settings, string key, int fallback)
        {
            string raw = settings[key];
            int value;
            if (Text.IsBlank(raw)) return fallback;
            if (!int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value) || value <= 0)
            {
                throw new DatastoreException("Setting " + key + " must be a positive whole number");
            }
            return value;
        }
    }
}
