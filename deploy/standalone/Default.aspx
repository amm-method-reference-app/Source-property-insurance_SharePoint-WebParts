<%@ Page Language="C#" EnableViewState="false" %>
<%@ Register Assembly="PropertyInsurance.Web" Namespace="PropertyInsurance.Web" TagPrefix="pi" %>
<!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.0 Transitional//EN" "http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd">
<!--
  Standalone ASP.NET 3.5 host page for the web parts, for use where SharePoint is not installed (a plain IIS 7.5 site on
  Windows Server 2008 R2). In SharePoint the same parts are placed on a web part page from the Web Part gallery instead.
  Every part decides by itself whether it belongs to the page area in ?area=..., so one zone holds them all.
  NOT RUN: this page has never been served on this machine.
-->
<html xmlns="http://www.w3.org/1999/xhtml">
<head runat="server">
    <title>Property Insurance (training system, synthetic data)</title>
    <link rel="stylesheet" type="text/css" href="pi.css" />
</head>
<body>
    <form id="piForm" runat="server">
        <asp:WebPartManager ID="partManager" runat="server" />
        <div id="pi-banner">Property Insurance &ndash; non-production training system, synthetic data only</div>
        <div id="pi-layout">
            <div id="pi-side">
                <asp:WebPartZone ID="zoneSide" runat="server" LayoutOrientation="Vertical" HeaderText="" AllowLayoutChange="false">
                    <ZoneTemplate>
                        <pi:SignInPart ID="signIn" runat="server" />
                        <pi:NavigationPart ID="nav" runat="server" />
                    </ZoneTemplate>
                </asp:WebPartZone>
            </div>
            <div id="pi-main">
                <asp:WebPartZone ID="zoneMain" runat="server" LayoutOrientation="Vertical" HeaderText="" AllowLayoutChange="false">
                    <ZoneTemplate>
                        <pi:DashboardPart ID="dashboard" runat="server" />
                        <pi:AccountPart ID="account" runat="server" />
                        <pi:CustomerSearchPart ID="customerSearch" runat="server" />
                        <pi:CustomerDetailPart ID="customerDetail" runat="server" />
                        <pi:PolicySearchPart ID="policySearch" runat="server" />
                        <pi:PolicyQuotePart ID="policyQuote" runat="server" />
                        <pi:PolicyDetailPart ID="policyDetail" runat="server" />
                        <pi:ClaimSearchPart ID="claimSearch" runat="server" />
                        <pi:ClaimDetailPart ID="claimDetail" runat="server" />
                        <pi:FraudQueuePart ID="fraudQueue" runat="server" />
                        <pi:ReferralQueuePart ID="referralQueue" runat="server" />
                        <pi:WorksheetPart ID="worksheet" runat="server" />
                        <pi:RatingTablesPart ID="ratingTables" runat="server" />
                        <pi:InvoicePart ID="invoices" runat="server" />
                        <pi:RefundPart ID="refunds" runat="server" />
                        <pi:CommissionAgingPart ID="commissions" runat="server" />
                        <pi:TreatyPart ID="treaties" runat="server" />
                        <pi:DocumentsPart ID="documents" runat="server" />
                        <pi:TaskListPart ID="tasks" runat="server" />
                        <pi:NotificationPart ID="notifications" runat="server" />
                        <pi:CorrespondencePart ID="letters" runat="server" />
                        <pi:ReportsPart ID="reports" runat="server" />
                        <pi:UserAdminPart ID="userAdmin" runat="server" />
                        <pi:SettingsAdminPart ID="settingsAdmin" runat="server" />
                        <pi:AuditSearchPart ID="auditSearch" runat="server" />
                        <pi:OperationsPart ID="operations" runat="server" />
                    </ZoneTemplate>
                </asp:WebPartZone>
            </div>
        </div>
    </form>
</body>
</html>
