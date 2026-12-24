// Safety checks shared by every import, seed and reset tool. A tool may only touch a datastore that
//   1. is on this machine (or the in-memory test store),
//   2. carries the exact demo marker row written by "init", and
//   3. for seeding, holds no business data yet; for deleting, the operator typed the confirmation phrase.
using System;
using System.Collections.Generic;
using System.Reflection;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tools
{
    /// <summary>Raised when a tool refuses to touch a datastore. DbTool maps it to exit code 3.</summary>
    public sealed class DemoGuardException : PropertyInsuranceException
    {
        public DemoGuardException(string message) : base(message) { }
    }

    public static class DemoGuard
    {
        public const string MarkerTitle = "Property Insurance DEMO - training data only";
        public const string ResetPhrase = "DELETE DEMO DATA";

        public static bool IsLocalHost(string dataSource)
        {
            if (Text.IsBlank(dataSource)) return false;
            string h = dataSource.Trim().ToLowerInvariant();
            foreach (string prefix in new string[] { "tcp:", "np:", "lpc:" })
            {
                if (h.StartsWith(prefix)) h = h.Substring(prefix.Length);
            }
            int slash = h.IndexOf('\\');
            if (slash >= 0) h = h.Substring(0, slash);
            int comma = h.IndexOf(',');
            if (comma >= 0) h = h.Substring(0, comma);
            return h == "." || h == "(local)" || h == "localhost" || h == "127.0.0.1" || h == "::1" || h == "memory"
                || h == Environment.MachineName.ToLowerInvariant();
        }

        public static void RequireLocal(IStore store)
        {
            if (!IsLocalHost(store.DataSource))
            {
                throw new DemoGuardException("Refusing to use " + store.Describe() + ": the server is not this machine. Demo tools only run against a local database.");
            }
        }

        /// <summary>The database name must say it is a demo store, so a shared database is never initialised by mistake.</summary>
        public static void RequireDemoName(IStore store)
        {
            string name = store.DatabaseName;
            if (Text.IsBlank(name) || name.IndexOf("Demo", StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new DemoGuardException("Refusing to use database '" + name + "': its name must contain 'Demo'.");
            }
        }

        public static void RequireMarker(IStore store)
        {
            bool marked;
            try
            {
                marked = store.Exists<DemoMarker>(new Query().Eq("Title", MarkerTitle));
            }
            catch (DatastoreException ex)
            {
                throw new DemoGuardException("Refusing to use " + store.Describe() + ": the demo marker cannot be read (" + ex.Message + "). Run 'init' on a new empty demo database first.");
            }
            if (!marked)
            {
                throw new DemoGuardException("Refusing to use " + store.Describe() + ": it does not carry the demo marker '" + MarkerTitle + "'.");
            }
        }

        public static Dictionary<string, int> RowCounts(IStore store)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>();
            MethodInfo count = typeof(IStore).GetMethod("Count");
            foreach (Type t in EntityCatalog.All)
            {
                MethodInfo closed = count.MakeGenericMethod(t);
                counts[EntityMap.For(t).Table] = (int)closed.Invoke(store, new object[] { new Query() });
            }
            return counts;
        }

        /// <summary>A seed target must be empty apart from the marker row.</summary>
        public static void RequireEmptyForSeed(IStore store)
        {
            List<string> used = new List<string>();
            foreach (KeyValuePair<string, int> kv in RowCounts(store))
            {
                if (kv.Key != "DemoMarker" && kv.Value > 0) used.Add(kv.Key + "=" + kv.Value);
            }
            if (used.Count > 0)
            {
                throw new DemoGuardException("Refusing to seed " + store.Describe() + ": it already holds data (" + string.Join(", ", used.ToArray())
                    + "). Seeding only runs on an empty demo database; use 'reset' first if you really want to start over.");
            }
        }

        public static void RequireTypedPhrase(string typed)
        {
            if (typed == null || typed.Trim() != ResetPhrase)
            {
                throw new DemoGuardException("Nothing was deleted: the confirmation phrase did not match. Type exactly: " + ResetPhrase);
            }
        }
    }
}
