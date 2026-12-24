// Minimal hand-rolled test harness (no NUnit/MSTest dependency, so the project stays buildable with only the
// .NET 3.5 SDK). Each group is a static method; a crash inside a group is recorded as a failure, never swallowed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PropertyInsurance.Tests
{
    public static class T
    {
        public static int Passed;
        public static int Failed;
        public static string Group = "";
        public static readonly List<string> Lines = new List<string>();
        public static readonly List<string> Failures = new List<string>();

        public static void Pass(string name)
        {
            Passed++;
            Lines.Add("PASS  " + Group + " / " + name);
        }

        public static void Fail(string name, string why)
        {
            Failed++;
            string line = "FAIL  " + Group + " / " + name + " :: " + why;
            Lines.Add(line);
            Failures.Add(line);
        }

        public static void Check(string name, bool condition)
        {
            if (condition) Pass(name); else Fail(name, "condition was false");
        }

        public static void Equal(string name, object expected, object actual)
        {
            if (object.Equals(expected, actual)) Pass(name);
            else Fail(name, "expected <" + Show(expected) + "> but was <" + Show(actual) + ">");
        }

        private static string Show(object o) { return o == null ? "null" : o.ToString(); }

        public static void Expect<E>(string name, Action action) where E : Exception
        {
            Expect<E>(name, null, action);
        }

        /// <summary>Passes only when the action throws E (or a subclass) and, if given, the message contains the text.</summary>
        public static void Expect<E>(string name, string messagePart, Action action) where E : Exception
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (!(ex is E)) { Fail(name, "expected " + typeof(E).Name + " but got " + ex.GetType().Name + ": " + ex.Message); return; }
                if (messagePart != null && ex.Message.IndexOf(messagePart, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    Fail(name, "message <" + ex.Message + "> does not contain <" + messagePart + ">");
                    return;
                }
                Pass(name);
                return;
            }
            Fail(name, "no exception; expected " + typeof(E).Name);
        }
    }

    public static class Program
    {
        private static int groups;

        private static void Run(string name, Action body)
        {
            T.Group = name;
            groups++;
            int failedBefore = T.Failed;
            try
            {
                body();
            }
            catch (Exception ex)
            {
                T.Fail("group crashed", ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
            }
            Console.WriteLine("{0,-28} {1}", name, T.Failed == failedBefore ? "ok" : "FAILED");
        }

        public static int Main(string[] args)
        {
            string outFile = null;
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--out") outFile = args[i + 1];

            Console.WriteLine("Property Insurance (SharePoint 2010 sample) test run");
            Console.WriteLine("CLR: " + Environment.Version + "  OS: " + Environment.OSVersion.VersionString);
            Console.WriteLine("Store under test: MemoryStore (in-memory simulation, NOT SQL Server)");
            DateTime started = DateTime.Now;

            Run("core-money-text-csv", CoreTests.MoneyTextCsv);
            Run("core-validator", CoreTests.ValidatorRules);
            Run("core-memorystore", CoreTests.MemoryStoreConstraints);
            Run("core-status-rules", CoreTests.StatusRules);
            Run("security-auth", SecurityTests.Authentication);
            Run("security-authz-admin", SecurityTests.AuthorizationAndAdmin);
            Run("customers-properties", PolicyTests.CustomersAndProperties);
            Run("underwriting-rating", PolicyTests.UnderwritingAndRating);
            Run("policy-lifecycle", PolicyTests.PolicyLifecycle);
            Run("billing-refunds", PolicyTests.BillingAndRefunds);
            Run("claims-lifecycle", ClaimTests.ClaimLifecycle);
            Run("claims-approvals", ClaimTests.ApprovalsAndReserves);
            Run("claims-fraud-recovery", ClaimTests.FraudAndRecovery);
            Run("batch-jobs", BatchTests.Jobs);
            Run("batch-failure-modes", BatchTests.FailureModes);
            Run("transaction-rollback", BatchTests.Rollback);
            Run("optimistic-concurrency", BatchTests.Concurrency);
            Run("documents", WorkflowTests.Documents);
            Run("correspondence-tasks", WorkflowTests.CorrespondenceAndTasks);
            Run("reports-csv", WorkflowTests.Reports);
            Run("demo-guard", GuardTests.Guard);
            Run("seed-and-invariants", GuardTests.SeedAndInvariants);

            TimeSpan took = DateTime.Now - started;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Property Insurance (SharePoint 2010 sample) - test results");
            sb.AppendLine("CLR " + Environment.Version + "; " + Environment.OSVersion.VersionString + "; store: MemoryStore (NOT SQL Server, NOT the .NET 3.5 runtime)");
            sb.AppendLine("Groups: " + groups + "  Passed: " + T.Passed + "  Failed: " + T.Failed + "  Elapsed seconds: " + took.TotalSeconds.ToString("0.0"));
            sb.AppendLine();
            foreach (string line in T.Lines) sb.AppendLine(line);
            if (outFile != null) File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8);

            foreach (string f in T.Failures) Console.WriteLine(f);
            Console.WriteLine("Groups: {0}  Passed: {1}  Failed: {2}  Elapsed: {3:0.0}s", groups, T.Passed, T.Failed, took.TotalSeconds);
            return T.Failed == 0 ? 0 : 1;
        }
    }
}
