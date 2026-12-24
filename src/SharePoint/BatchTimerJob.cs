// SharePoint timer job and feature receiver. This is the only code that references SharePoint types; everything it
// calls (AppServices, BatchRunner) is plain .NET and is exercised by the tests and the command-line runner.
// The SharePoint API shapes used here are NOT verified against Microsoft.SharePoint.dll (see stubs).
using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.SharePoint;
using Microsoft.SharePoint.Administration;
using PropertyInsurance.Core;

namespace PropertyInsurance.SharePoint
{
    /// <summary>
    /// Runs the five batch jobs once a day. The timer service process does not read the web application's web.config,
    /// so the job reads the same settings from a configuration file (default below, overridable through the job's
    /// property bag). The file holds the connection string and must be readable by the farm timer account only.
    /// </summary>
    public sealed class BatchTimerJob : SPJobDefinition
    {
        public const string JobName = "PropertyInsurance Daily Batch";
        public const string ConfigKey = "PI.ConfigFile";
        public const string DefaultConfigFile = @"C:\PropertyInsurance\PropertyInsurance.Batch.exe.config";

        // SharePoint instantiates persisted job classes through the public parameterless constructor.
        public BatchTimerJob() : base() { }

        public BatchTimerJob(SPWebApplication webApplication)
            : base(JobName, webApplication, null, SPJobLockType.Job)
        {
            Title = JobName;
        }

        private string ConfigFile()
        {
            string path = Properties == null ? null : Properties[ConfigKey] as string;
            return Text.IsBlank(path) ? DefaultConfigFile : path;
        }

        public override void Execute(Guid targetInstanceId)
        {
            RunBatch(ConfigFile(), DateTime.Today, "sharepoint-timer");
        }

        /// <summary>
        /// Runs every job in order. One failing job does not stop the others; the failures are collected and raised at the
        /// end so SharePoint records the timer job as failed. Each run is also written to JobRun and ErrorLog by the runner.
        /// </summary>
        public static List<JobResult> RunBatch(string configFile, DateTime asOf, string startedBy)
        {
            AppServices app = AppServices.FromConfigFile(configFile);
            List<JobResult> results = new List<JobResult>();
            List<string> problems = new List<string>();
            foreach (string name in BatchRunner.JobOrder)
            {
                try
                {
                    results.Add(app.Batch.RunScheduled(name, asOf, startedBy));
                }
                catch (PropertyInsuranceException ex)
                {
                    problems.Add(name + ": " + ex.Message);
                }
            }
            if (problems.Count > 0) throw new InvalidOperationException("Batch run finished with failures: " + string.Join("; ", problems.ToArray()));
            return results;
        }
    }

    /// <summary>Feature scope WebApplication: installs the daily timer job on activation and removes it on deactivation.</summary>
    public sealed class BatchFeatureReceiver : SPFeatureReceiver
    {
        public override void FeatureActivated(SPFeatureReceiverProperties properties)
        {
            SPWebApplication app = ParentApplication(properties);
            RemoveExisting(app);
            BatchTimerJob job = new BatchTimerJob(app);
            SPDailySchedule schedule = new SPDailySchedule();
            schedule.BeginHour = 2;
            schedule.BeginMinute = 0;
            schedule.BeginSecond = 0;
            schedule.EndHour = 2;
            schedule.EndMinute = 30;
            schedule.EndSecond = 0;
            job.Schedule = schedule;
            job.Update();
        }

        public override void FeatureDeactivating(SPFeatureReceiverProperties properties)
        {
            RemoveExisting(ParentApplication(properties));
        }

        public override void FeatureInstalled(SPFeatureReceiverProperties properties) { }
        public override void FeatureUninstalling(SPFeatureReceiverProperties properties) { }

        private static SPWebApplication ParentApplication(SPFeatureReceiverProperties properties)
        {
            SPWebApplication app = properties == null || properties.Feature == null ? null : properties.Feature.Parent as SPWebApplication;
            if (app == null) throw new InvalidOperationException("This feature must be activated on a web application");
            return app;
        }

        private static void RemoveExisting(SPWebApplication app)
        {
            List<SPJobDefinition> existing = new List<SPJobDefinition>();
            foreach (object o in app.JobDefinitions)
            {
                SPJobDefinition d = o as SPJobDefinition;
                if (d != null && d.Name == BatchTimerJob.JobName) existing.Add(d);
            }
            foreach (SPJobDefinition d in existing) d.Delete();
        }
    }
}
