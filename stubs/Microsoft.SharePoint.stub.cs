// COMPILE-CHECK STUB, NOT THE REAL SHAREPOINT API.
// Microsoft.SharePoint.dll is not available on this machine and may not be redistributed. This file declares only the
// handful of members src\SharePoint uses, with shapes taken from the author's recollection of the SharePoint 2010 object
// model. Verified against Microsoft Learn: only that SPJobDefinition is a public abstract class derived from
// SPPersistedObject in Microsoft.SharePoint.Administration (Microsoft.SharePoint.dll), not available in sandboxed
// solutions. NOT verified against any documentation: constructor overloads, Execute(Guid), Schedule, Properties,
// JobDefinitions, SPFeatureReceiver member signatures, SPMinuteSchedule/SPDailySchedule property names.
// A successful compile against this stub therefore proves nothing about the real assembly. Build against the real
// Microsoft.SharePoint.dll on a SharePoint 2010 server before use (docs/TESTING.md, "Not run").
using System;
using System.Collections;

namespace Microsoft.SharePoint
{
    public abstract class SPFeatureReceiver
    {
        public abstract void FeatureActivated(SPFeatureReceiverProperties properties);
        public abstract void FeatureDeactivating(SPFeatureReceiverProperties properties);
        public abstract void FeatureInstalled(SPFeatureReceiverProperties properties);
        public abstract void FeatureUninstalling(SPFeatureReceiverProperties properties);
    }

    public sealed class SPFeatureReceiverProperties
    {
        public SPFeature Feature { get { return null; } }
    }

    public sealed class SPFeature
    {
        public object Parent { get { return null; } }
    }
}

namespace Microsoft.SharePoint.Administration
{
    public abstract class SPPersistedObject
    {
        public string Name { get { return null; } }
        public Hashtable Properties { get { return null; } }
        public virtual void Update() { }
        public virtual void Delete() { }
    }

    public abstract class SPService : SPPersistedObject { }
    public sealed class SPServer : SPPersistedObject { }

    public enum SPJobLockType { None = 0, ContentDatabase = 1, Job = 2 }

    public abstract class SPSchedule { }

    public sealed class SPDailySchedule : SPSchedule
    {
        public int BeginHour, BeginMinute, BeginSecond, EndHour, EndMinute, EndSecond;
    }

    public abstract class SPJobDefinition : SPPersistedObject
    {
        protected SPJobDefinition() { }
        protected SPJobDefinition(string name, SPWebApplication webApplication, SPServer server, SPJobLockType lockType) { }
        public SPSchedule Schedule { get { return null; } set { } }
        public string Title { get { return null; } set { } }
        public abstract void Execute(Guid targetInstanceId);
    }

    public sealed class SPJobDefinitionCollection : IEnumerable
    {
        public IEnumerator GetEnumerator() { return new object[0].GetEnumerator(); }
        public void Add(SPJobDefinition job) { }
    }

    public sealed class SPWebApplication : SPPersistedObject
    {
        public SPJobDefinitionCollection JobDefinitions { get { return null; } }
    }
}
