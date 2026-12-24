// Personalization provider that stores nothing. The standalone ASP.NET host (deploy\standalone) uses it so the page
// does not need the ASP.NET membership/personalization database; SharePoint supplies its own provider and ignores this.
using System;
using System.Collections.Specialized;
using System.Web.UI.WebControls.WebParts;

namespace PropertyInsurance.Web
{
    public sealed class NoPersonalizationProvider : PersonalizationProvider
    {
        private string applicationName = "PropertyInsurance";

        public override string ApplicationName
        {
            get { return applicationName; }
            set { applicationName = value; }
        }

        protected override void LoadPersonalizationBlobs(WebPartManager webPartManager, string path, string userName, ref byte[] sharedDataBlob, ref byte[] userDataBlob)
        {
            sharedDataBlob = null;
            userDataBlob = null;
        }

        protected override void ResetPersonalizationBlob(WebPartManager webPartManager, string path, string userName) { }

        protected override void SavePersonalizationBlob(WebPartManager webPartManager, string path, string userName, byte[] dataBlob) { }

        public override PersonalizationStateInfoCollection FindState(PersonalizationScope scope, PersonalizationStateQuery query, int pageIndex, int pageSize, out int totalRecords)
        {
            totalRecords = 0;
            return new PersonalizationStateInfoCollection();
        }

        public override int GetCountOfState(PersonalizationScope scope, PersonalizationStateQuery query)
        {
            return 0;
        }

        public override int ResetState(PersonalizationScope scope, string[] paths, string[] usernames)
        {
            return 0;
        }

        public override int ResetUserState(string path, DateTime userInactiveSinceDate)
        {
            return 0;
        }
    }
}
