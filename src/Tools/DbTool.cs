// Command-line database tool: schema script, init, seed, counts, reset, and an in-memory smoke seed.
// Every command that writes first passes the DemoGuard checks. Connection strings and passwords are read from
// arguments or environment variables; nothing secret is stored in this file or in any config template.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PropertyInsurance.Core;
using PropertyInsurance.Seed;

namespace PropertyInsurance.Tools
{
    public static class DbTool
    {
        public const string ConnectionVariable = "PI_DEMO_CONNECTION";
        public const string PasswordVariable = "PI_DEMO_PASSWORD";
        public const string DocumentsVariable = "PI_DEMO_DOCUMENTS";

        private const string Usage =
            "PropertyInsurance DbTool (demo data only)\r\n" +
            "  script-schema <file>                  write the generated SQL Server schema script\r\n" +
            "  init                                  create tables and procedures in an empty local demo database, write the demo marker\r\n" +
            "  seed [--customers N] [--as-of yyyy-MM-dd]\r\n" +
            "                                        load synthetic data through the real services (target must be empty)\r\n" +
            "  counts                                row count per table\r\n" +
            "  reset [--confirm \"DELETE DEMO DATA\"]  delete all demo rows (asks for the phrase when --confirm is absent)\r\n" +
            "  memory-smoke [--customers N]          init + seed an in-memory test store and print counts (no database)\r\n" +
            "Options: --connection <string> (or env " + ConnectionVariable + "), --documents <folder> (or env " + DocumentsVariable + ")\r\n" +
            "Seed password comes from env " + PasswordVariable + ". Exit codes: 0 ok, 1 error, 2 usage, 3 refused by the demo guard.";

        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0) { Console.WriteLine(Usage); return 2; }
                string command = args[0].ToLowerInvariant();
                Dictionary<string, string> opts = ParseOptions(args, 1);
                switch (command)
                {
                    case "script-schema": return ScriptSchema(args);
                    case "init": return Init(opts);
                    case "seed": return Seed(opts);
                    case "counts": return Counts(opts);
                    case "reset": return Reset(opts);
                    case "memory-smoke": return MemorySmoke(opts);
                    default:
                        Console.WriteLine(Usage);
                        return 2;
                }
            }
            catch (DemoGuardException ex)
            {
                Console.Error.WriteLine("REFUSED: " + ex.Message);
                return 3;
            }
            catch (PropertyInsuranceException ex)
            {
                Console.Error.WriteLine("ERROR: " + ex.Message);
                return 1;
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine("USAGE: " + ex.Message);
                return 2;
            }
        }

        private static Dictionary<string, string> ParseOptions(string[] args, int start)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = start; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) continue;
                string key = args[i].Substring(2);
                string value = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : "true";
                d[key] = value;
            }
            return d;
        }

        private static string Opt(Dictionary<string, string> o, string key, string variable)
        {
            string v;
            if (o.TryGetValue(key, out v) && !Text.IsBlank(v)) return v;
            return variable == null ? null : Environment.GetEnvironmentVariable(variable);
        }

        private static SqlStore OpenSql(Dictionary<string, string> o)
        {
            string cs = Opt(o, "connection", ConnectionVariable);
            if (Text.IsBlank(cs)) throw new ArgumentException("No connection string. Pass --connection or set " + ConnectionVariable + ".");
            return new SqlStore(cs);
        }

        private static int ScriptSchema(string[] args)
        {
            if (args.Length < 2) throw new ArgumentException("script-schema needs an output file path");
            File.WriteAllText(args[1], SchemaBuilder.FullScript(), new UTF8Encoding(false));
            Console.WriteLine("Wrote " + args[1] + " (" + EntityCatalog.All.Length + " tables).");
            return 0;
        }

        private static int Init(Dictionary<string, string> o)
        {
            SqlStore store = OpenSql(o);
            DemoGuard.RequireLocal(store);
            DemoGuard.RequireDemoName(store);
            string reason;
            if (!store.IsReachable(out reason)) throw new DatastoreException("Cannot reach " + store.Describe() + ": " + reason);
            if (store.TableCount() > 0) throw new DemoGuardException("Refusing to initialise " + store.Describe() + ": the database already has tables.");
            foreach (string batch in SchemaBuilder.SplitBatches(SchemaBuilder.FullScript())) store.ExecuteScript(batch);
            string procedures = Opt(o, "procedures", null);
            if (Text.IsBlank(procedures)) procedures = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "procedures.sql");
            if (File.Exists(procedures))
            {
                foreach (string batch in SchemaBuilder.SplitBatches(File.ReadAllText(procedures))) store.ExecuteScript(batch);
                Console.WriteLine("Applied procedures from " + procedures);
            }
            else
            {
                Console.WriteLine("No procedures.sql found next to the tool; stored procedures were not created.");
            }
            DemoSeeder.Initialize(store);
            Console.WriteLine("Initialised " + store.Describe() + " with " + EntityCatalog.All.Length + " tables and the demo marker.");
            return 0;
        }

        private static SeedOptions SeedOptionsFrom(Dictionary<string, string> o, bool memory)
        {
            SeedOptions s = new SeedOptions();
            string n = Opt(o, "customers", null);
            if (n != null) s.Customers = int.Parse(n, CultureInfo.InvariantCulture);
            string asOf = Opt(o, "as-of", null);
            if (asOf != null) s.AsOf = DateTime.ParseExact(asOf, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            s.Password = Environment.GetEnvironmentVariable(PasswordVariable);
            if (Text.IsBlank(s.Password))
            {
                if (!memory) throw new ArgumentException("Set " + PasswordVariable + " to the password for the synthetic demo users (10+ characters, letter and digit).");
                // The in-memory run is throw-away, so use a random password that is never printed.
                s.Password = "Mem" + TokenUtil.NewToken().Substring(0, 12) + "7";
            }
            string docs = Opt(o, "documents", DocumentsVariable);
            if (Text.IsBlank(docs))
            {
                if (!memory) throw new ArgumentException("No document folder. Pass --documents or set " + DocumentsVariable + ".");
                docs = Path.Combine(Path.GetTempPath(), "pi-demo-documents-" + Guid.NewGuid().ToString("N"));
            }
            s.DocumentFolder = docs;
            if (memory) s.Iterations = 1000; // faster hashing for a throw-away store; real runs use the default
            return s;
        }

        private static int Seed(Dictionary<string, string> o)
        {
            SqlStore store = OpenSql(o);
            SeedReport report = DemoSeeder.Run(store, SeedOptionsFrom(o, false));
            PrintReport(report);
            return 0;
        }

        private static int MemorySmoke(Dictionary<string, string> o)
        {
            MemoryStore store = new MemoryStore();
            store.DatabaseName = "PropertyInsuranceDemo";
            DemoSeeder.Initialize(store);
            SeedOptions options = SeedOptionsFrom(o, true);
            SeedReport report = DemoSeeder.Run(store, options);
            PrintReport(report);
            try { if (Directory.Exists(options.DocumentFolder)) Directory.Delete(options.DocumentFolder, true); }
            catch (IOException) { Console.WriteLine("Note: temporary document folder was left in place: " + options.DocumentFolder); }
            return 0;
        }

        private static void PrintReport(SeedReport report)
        {
            Console.WriteLine("Seed complete. Row counts:");
            int total = 0;
            foreach (KeyValuePair<string, int> kv in report.Counts)
            {
                Console.WriteLine("  " + kv.Key.PadRight(20) + kv.Value.ToString(CultureInfo.InvariantCulture).PadLeft(7));
                total += kv.Value;
            }
            Console.WriteLine("  " + "TOTAL".PadRight(20) + total.ToString(CultureInfo.InvariantCulture).PadLeft(7));
            Console.WriteLine("Batch jobs run:");
            foreach (JobResult j in report.Jobs)
            {
                Console.WriteLine("  " + j.JobName.PadRight(12) + j.Status.PadRight(12) + "processed=" + j.Processed + " failed=" + j.Failed + " skipped=" + j.Skipped);
            }
            foreach (string n in report.Notes) Console.WriteLine("Note: " + n);
            foreach (string s in report.Skipped) Console.WriteLine("Skipped: " + s);
        }

        private static int Counts(Dictionary<string, string> o)
        {
            SqlStore store = OpenSql(o);
            DemoGuard.RequireLocal(store);
            DemoGuard.RequireMarker(store);
            int total = 0;
            foreach (KeyValuePair<string, int> kv in DemoGuard.RowCounts(store))
            {
                Console.WriteLine(kv.Key.PadRight(20) + kv.Value.ToString(CultureInfo.InvariantCulture).PadLeft(7));
                total += kv.Value;
            }
            Console.WriteLine("TOTAL".PadRight(20) + total.ToString(CultureInfo.InvariantCulture).PadLeft(7));
            return 0;
        }

        private static int Reset(Dictionary<string, string> o)
        {
            SqlStore store = OpenSql(o);
            DemoGuard.RequireLocal(store);
            DemoGuard.RequireDemoName(store);
            DemoGuard.RequireMarker(store);
            string phrase = Opt(o, "confirm", null);
            if (phrase == null)
            {
                Console.WriteLine("This deletes every row in " + store.Describe() + " (the demo marker stays).");
                Console.Write("Type " + DemoGuard.ResetPhrase + " to continue: ");
                phrase = Console.ReadLine();
            }
            DemoGuard.RequireTypedPhrase(phrase);
            for (int i = EntityCatalog.All.Length - 1; i >= 0; i--)
            {
                Type t = EntityCatalog.All[i];
                if (t == typeof(DemoMarker)) continue;
                store.DeleteAll(t);
            }
            Console.WriteLine("Deleted all demo rows. Uploaded files under the document folder are not touched; remove them by hand.");
            return 0;
        }
    }
}
