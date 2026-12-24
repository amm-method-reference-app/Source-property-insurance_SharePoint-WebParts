// Command-line batch runner. Windows Task Scheduler (or an operator) runs this; the SharePoint timer job
// runs the same BatchRunner in-process. Exit codes: 0 all jobs succeeded, 1 a job finished with errors or failed,
// 2 usage error, 3 configuration or database not reachable.
//
//   PropertyInsurance.Batch.exe list
//   PropertyInsurance.Batch.exe run --all [--as-of yyyy-MM-dd]
//   PropertyInsurance.Batch.exe run --job Renewal [--as-of yyyy-MM-dd]
//   PropertyInsurance.Batch.exe status [--limit 20]
using System;
using System.Collections.Generic;
using System.Globalization;
using PropertyInsurance.Core;

namespace PropertyInsurance.Batch
{
    public static class BatchProgram
    {
        private const string RunnerName = "console-runner";

        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0) return Usage("No command given.");
                string command = args[0].ToLowerInvariant();
                Dictionary<string, string> options = ParseOptions(args, 1);

                AppServices app = AppServices.FromConfiguration();
                string problem;
                if (!app.Store.IsReachable(out problem))
                {
                    Console.Error.WriteLine("Database not reachable: " + problem);
                    return 3;
                }
                Console.WriteLine("Datastore: " + app.Store.Describe());

                switch (command)
                {
                    case "list": return ListJobs(app);
                    case "run": return Run(app, options);
                    case "status": return ShowStatus(app, options);
                    default: return Usage("Unknown command '" + args[0] + "'.");
                }
            }
            catch (ValidationException ex)
            {
                Console.Error.WriteLine("Invalid input: " + string.Join("; ", new List<string>(ex.Errors).ToArray()));
                return 2;
            }
            catch (DatastoreException ex)
            {
                Console.Error.WriteLine("Configuration or database problem: " + ex.Message);
                return 3;
            }
            catch (PropertyInsuranceException ex)
            {
                Console.Error.WriteLine("Refused: " + ex.Message);
                return 1;
            }
        }

        private static int ListJobs(AppServices app)
        {
            foreach (string name in BatchRunner.JobOrder)
            {
                BatchJob job = app.Batch.Find(name);
                Console.WriteLine(job.Name.PadRight(12) + job.Description);
            }
            return 0;
        }

        private static int Run(AppServices app, Dictionary<string, string> options)
        {
            DateTime asOf = ParseAsOf(options, app.Clock.Today);
            List<JobResult> results = new List<JobResult>();
            if (options.ContainsKey("all"))
            {
                results = app.Batch.RunAll(asOf, RunnerName);
            }
            else if (options.ContainsKey("job"))
            {
                results.Add(app.Batch.RunScheduled(options["job"], asOf, RunnerName));
            }
            else
            {
                return Usage("run needs --all or --job <name>.");
            }

            bool clean = true;
            foreach (JobResult r in results)
            {
                Console.WriteLine(Describe(r));
                if (r.Status != Status.Succeeded) clean = false;
            }
            return clean ? 0 : 1;
        }

        private static int ShowStatus(AppServices app, Dictionary<string, string> options)
        {
            int limit = 20;
            if (options.ContainsKey("limit") && !int.TryParse(options["limit"], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit))
            {
                return Usage("--limit must be a whole number.");
            }
            Principal op = app.Batch.OperatorPrincipal();
            foreach (JobRun r in app.Admin.JobRuns(op, null, limit))
            {
                Console.WriteLine(r.Id.ToString(CultureInfo.InvariantCulture).PadLeft(6) + "  " + r.JobName.PadRight(11)
                    + r.Status.PadRight(12) + Text.Fmt(r.StartedOn) + "  processed " + r.Processed + ", failed " + r.Failed);
            }
            return 0;
        }

        public static string Describe(JobResult r)
        {
            return r.JobName + ": " + r.Status + " (run " + r.RunId + ") processed " + r.Processed
                + ", skipped " + r.Skipped + ", failed " + r.Failed
                + (Text.IsBlank(r.Message) ? "" : " - " + r.Message);
        }

        private static DateTime ParseAsOf(Dictionary<string, string> options, DateTime fallback)
        {
            string raw;
            if (!options.TryGetValue("as-of", out raw)) return fallback.Date;
            DateTime parsed;
            if (!DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                throw new ValidationException(new string[] { "--as-of must look like 2026-12-31" });
            }
            return parsed.Date;
        }

        private static Dictionary<string, string> ParseOptions(string[] args, int start)
        {
            Dictionary<string, string> options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = start; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                string key = args[i].Substring(2);
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                options[key] = hasValue ? args[++i] : "true";
            }
            return options;
        }

        private static int Usage(string message)
        {
            Console.Error.WriteLine(message);
            Console.Error.WriteLine("Usage: PropertyInsurance.Batch.exe list | run (--all | --job <name>) [--as-of yyyy-MM-dd] | status [--limit n]");
            return 2;
        }
    }
}

