// Domain entities and status vocabularies. Money is System.Decimal; dates are DateTime (no time zone).
// Entities map 1:1 to tables through [Table]; sql/schema.sql is generated from these classes.
using System;
using System.Collections.Generic;

namespace PropertyInsurance.Core
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ReferencesAttribute : Attribute
    {
        private readonly Type target;
        public ReferencesAttribute(Type target) { this.target = target; }
        public Type Target { get { return target; } }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class NonNegativeAttribute : Attribute { }

    public static class Status
    {
        public const string Active = "Active";
        public const string Inactive = "Inactive";
        // Policy
        public const string Quoted = "Quoted";
        public const string Referred = "Referred";
        public const string Declined = "Declined";
        public const string InForce = "InForce";
        public const string Cancelled = "Cancelled";
        public const string Expired = "Expired";
        // Claim
        public const string Open = "Open";
        public const string Investigating = "Investigating";
        public const string Settled = "Settled";
        public const string Closed = "Closed";
        public const string Denied = "Denied";
        public const string Reopened = "Reopened";
        // Payments, refunds, referrals
        public const string Pending = "Pending";
        public const string Approved = "Approved";
        public const string Issued = "Issued";
        public const string Voided = "Voided";
        public const string Rejected = "Rejected";
        public const string Requested = "Requested";
        // Billing
        public const string Paid = "Paid";
        public const string PartPaid = "PartPaid";
        public const string Overdue = "Overdue";
        public const string Void = "Void";
        public const string Posted = "Posted";
        public const string Reversed = "Reversed";
        public const string Accrued = "Accrued";
        public const string ChargedBack = "ChargedBack";
        // Work items and jobs
        public const string Done = "Done";
        public const string InProgress = "InProgress";
        public const string Running = "Running";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";
        public const string Completed = "Completed";
    }

    public static class Roles
    {
        public const string Admin = "Admin";
        public const string Underwriter = "Underwriter";
        public const string Adjuster = "ClaimsAdjuster";
        public const string ClaimsManager = "ClaimsManager";
        public const string Billing = "BillingClerk";
        public const string Reinsurance = "ReinsuranceAnalyst";
        public const string Agent = "Agent";
        public const string Auditor = "Auditor";
        public const string Operator = "Operator";
        public static readonly string[] All = { Admin, Underwriter, Adjuster, ClaimsManager, Billing, Reinsurance, Agent, Auditor, Operator };
    }

    [Table("Customer")]
    public class Customer : Entity
    {
        [Unique, MaxLength(20)] public string CustomerNo { get; set; }
        [MaxLength(60)] public string FirstName { get; set; }
        [MaxLength(60), Indexed] public string LastName { get; set; }
        [MaxLength(120), NullableColumn] public string Email { get; set; }
        [MaxLength(20), NullableColumn] public string Phone { get; set; }
        [MaxLength(80)] public string Street { get; set; }
        [MaxLength(60)] public string City { get; set; }
        [MaxLength(2)] public string State { get; set; }
        [MaxLength(5)] public string Postal { get; set; }
        public DateTime? DateOfBirth { get; set; }
        [MaxLength(14)] public string Status { get; set; }
        public DateTime CreatedOn { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        [NotMapped] public string FullName { get { return FirstName + " " + LastName; } }
    }

    [Table("Property")]
    public class Property : Entity
    {
        [References(typeof(Customer)), Indexed] public int CustomerId { get; set; }
        [Unique, MaxLength(20)] public string PropertyNo { get; set; }
        [MaxLength(80)] public string Street { get; set; }
        [MaxLength(60)] public string City { get; set; }
        [MaxLength(2)] public string State { get; set; }
        [MaxLength(5)] public string Postal { get; set; }
        public int YearBuilt { get; set; }
        public int SquareFeet { get; set; }
        [MaxLength(12)] public string Construction { get; set; }
        [MaxLength(12)] public string Roof { get; set; }
        public int Stories { get; set; }
        public int ProtectionClass { get; set; }
        public bool HasSprinkler { get; set; }
        [MaxLength(4)] public string FloodZone { get; set; }
        [NonNegative] public decimal ReplacementValue { get; set; }
        public int RiskScore { get; set; }
        [MaxLength(14)] public string Status { get; set; }
    }

    [Table("Policy")]
    public class Policy : Entity
    {
        [Unique, MaxLength(24)] public string PolicyNo { get; set; }
        [References(typeof(Customer)), Indexed] public int CustomerId { get; set; }
        [References(typeof(Property)), Indexed] public int PropertyId { get; set; }
        [MaxLength(10)] public string Product { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
        public DateTime EffectiveDate { get; set; }
        public DateTime ExpirationDate { get; set; }
        [NonNegative] public decimal AnnualPremium { get; set; }
        [NonNegative] public decimal Deductible { get; set; }
        [MaxLength(10)] public string AgentCode { get; set; }
        public int RenewalOfId { get; set; }
        public DateTime? CancelDate { get; set; }
        [MaxLength(200), NullableColumn] public string CancelReason { get; set; }
        public DateTime? BoundOn { get; set; }
        public DateTime CreatedOn { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
    }

    [Table("Coverage")]
    public class Coverage : Entity
    {
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [MaxLength(10)] public string Code { get; set; }
        [NonNegative] public decimal LimitAmount { get; set; }
        [NonNegative] public decimal Premium { get; set; }
    }

    [Table("PolicyTransaction")]
    public class PolicyTransaction : Entity
    {
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [MaxLength(12)] public string Type { get; set; }
        public DateTime EffectiveDate { get; set; }
        public decimal PremiumChange { get; set; }
        [MaxLength(200)] public string Note { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("RatingFactor")]
    public class RatingFactor : Entity
    {
        [MaxLength(16), Unique("rf")] public string Category { get; set; }
        [MaxLength(16), Unique("rf")] public string FactorKey { get; set; }
        [Scale(4)] public decimal Factor { get; set; }
        public bool Active { get; set; }
    }

    [Table("Moratorium")]
    public class Moratorium : Entity
    {
        [MaxLength(60)] public string Name { get; set; }
        [MaxLength(2)] public string State { get; set; }
        [MaxLength(5)] public string PostalPrefix { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        [MaxLength(200)] public string Reason { get; set; }
        public bool Active { get; set; }
    }

    [Table("Referral")]
    public class Referral : Entity
    {
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [MaxLength(200)] public string Reason { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
        [MaxLength(100)] public string RequestedBy { get; set; }
        [MaxLength(100), NullableColumn] public string DecidedBy { get; set; }
        public DateTime? DecidedOn { get; set; }
        [MaxLength(200), NullableColumn] public string DecisionNote { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("Claim")]
    public class Claim : Entity
    {
        [Unique, MaxLength(24)] public string ClaimNo { get; set; }
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        public DateTime LossDate { get; set; }
        public DateTime ReportedOn { get; set; }
        [MaxLength(12)] public string LossType { get; set; }
        [MaxLength(400)] public string Description { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
        [MaxLength(100), NullableColumn] public string AssignedTo { get; set; }
        [NonNegative] public decimal TotalReserve { get; set; }
        [NonNegative] public decimal TotalPaid { get; set; }
        [NonNegative] public decimal TotalRecovered { get; set; }
        public int FraudScore { get; set; }
        [MaxLength(14)] public string FraudStatus { get; set; }
        [MaxLength(200), NullableColumn] public string CloseReason { get; set; }
    }

    [Table("ClaimActivity")]
    public class ClaimActivity : Entity
    {
        [References(typeof(Claim)), Indexed] public int ClaimId { get; set; }
        [MaxLength(16)] public string Kind { get; set; }
        [MaxLength(400)] public string Text { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("Reserve")]
    public class Reserve : Entity
    {
        [References(typeof(Claim)), Indexed] public int ClaimId { get; set; }
        [MaxLength(12)] public string Category { get; set; }
        public decimal Change { get; set; }
        [NonNegative] public decimal RunningTotal { get; set; }
        [MaxLength(200)] public string Reason { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("ClaimPayment")]
    public class ClaimPayment : Entity
    {
        [References(typeof(Claim)), Indexed] public int ClaimId { get; set; }
        [MaxLength(80)] public string Payee { get; set; }
        [MaxLength(12)] public string Category { get; set; }
        [NonNegative] public decimal Amount { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
        [MaxLength(100)] public string RequestedBy { get; set; }
        [MaxLength(100), NullableColumn] public string ApprovedBy { get; set; }
        public DateTime? IssuedOn { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("Recovery")]
    public class Recovery : Entity
    {
        [References(typeof(Claim)), Indexed] public int ClaimId { get; set; }
        [MaxLength(12)] public string Kind { get; set; }
        [MaxLength(80)] public string Party { get; set; }
        [NonNegative] public decimal Expected { get; set; }
        [NonNegative] public decimal Recovered { get; set; }
        [MaxLength(14)] public string Status { get; set; }
    }

    [Table("Invoice")]
    public class Invoice : Entity
    {
        [Unique, MaxLength(24)] public string InvoiceNo { get; set; }
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [MaxLength(10)] public string Kind { get; set; }
        [NonNegative] public decimal Amount { get; set; }
        [NonNegative] public decimal PaidAmount { get; set; }
        public int Installment { get; set; }
        public DateTime IssuedOn { get; set; }
        public DateTime DueDate { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
    }

    [Table("BillingPayment")]
    public class BillingPayment : Entity
    {
        [References(typeof(Invoice)), Indexed] public int InvoiceId { get; set; }
        [References(typeof(Policy))] public int PolicyId { get; set; }
        [NonNegative] public decimal Amount { get; set; }
        [MaxLength(10)] public string Method { get; set; }
        [MaxLength(40)] public string Reference { get; set; }
        public DateTime ReceivedOn { get; set; }
        [MaxLength(100)] public string ReceivedBy { get; set; }
        [MaxLength(14)] public string Status { get; set; }
    }

    [Table("Refund")]
    public class Refund : Entity
    {
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [NonNegative] public decimal Amount { get; set; }
        [MaxLength(200)] public string Reason { get; set; }
        [MaxLength(14)] public string Status { get; set; }
        [MaxLength(100)] public string RequestedBy { get; set; }
        [MaxLength(100), NullableColumn] public string ApprovedBy { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("PaymentPlan")]
    public class PaymentPlan : Entity
    {
        [References(typeof(Policy)), Unique] public int PolicyId { get; set; }
        public int Installments { get; set; }
        [NonNegative] public decimal FeePerInstallment { get; set; }
        [MaxLength(14)] public string Status { get; set; }
    }

    [Table("Commission")]
    public class Commission : Entity
    {
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        [MaxLength(10)] public string AgentCode { get; set; }
        [Scale(4)] public decimal Rate { get; set; }
        public decimal Amount { get; set; }
        [MaxLength(14)] public string Status { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("Treaty")]
    public class Treaty : Entity
    {
        [Unique, MaxLength(20)] public string TreatyNo { get; set; }
        [MaxLength(80)] public string Name { get; set; }
        [MaxLength(80)] public string Reinsurer { get; set; }
        [Scale(4)] public decimal CededShare { get; set; }
        [NonNegative] public decimal RetentionLimit { get; set; }
        [NonNegative] public decimal TreatyLimit { get; set; }
        public DateTime EffectiveFrom { get; set; }
        public DateTime EffectiveTo { get; set; }
        public bool Active { get; set; }
    }

    [Table("Cession")]
    public class Cession : Entity
    {
        [References(typeof(Treaty)), Indexed] public int TreatyId { get; set; }
        [References(typeof(Policy)), Indexed] public int PolicyId { get; set; }
        public int ClaimId { get; set; }
        [MaxLength(10)] public string Kind { get; set; }
        public decimal Amount { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("Document")]
    public class Document : Entity
    {
        [MaxLength(12), Indexed] public string EntityType { get; set; }
        [Indexed] public int EntityId { get; set; }
        [MaxLength(60)] public string StoredName { get; set; }
        [MaxLength(120)] public string OriginalName { get; set; }
        [MaxLength(60)] public string ContentType { get; set; }
        public int SizeBytes { get; set; }
        [MaxLength(64)] public string Sha256 { get; set; }
        [MaxLength(20)] public string Category { get; set; }
        [MaxLength(100)] public string UploadedBy { get; set; }
        public DateTime UploadedOn { get; set; }
    }

    [Table("Template")]
    public class Template : Entity
    {
        [Unique, MaxLength(20)] public string Code { get; set; }
        [MaxLength(80)] public string Name { get; set; }
        [MaxLength(120)] public string Subject { get; set; }
        [MaxLength(2000)] public string Body { get; set; }
        public bool Active { get; set; }
    }

    [Table("Correspondence")]
    public class Correspondence : Entity
    {
        [MaxLength(12), Indexed] public string EntityType { get; set; }
        [Indexed] public int EntityId { get; set; }
        [MaxLength(20)] public string TemplateCode { get; set; }
        [MaxLength(120)] public string Subject { get; set; }
        [MaxLength(4000)] public string Body { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("TaskItem")]
    public class TaskItem : Entity
    {
        [MaxLength(120)] public string Title { get; set; }
        [MaxLength(400), NullableColumn] public string Notes { get; set; }
        [MaxLength(12)] public string EntityType { get; set; }
        public int EntityId { get; set; }
        [MaxLength(100), Indexed] public string AssignedTo { get; set; }
        public DateTime DueDate { get; set; }
        [MaxLength(14), Indexed] public string Status { get; set; }
        public int Priority { get; set; }
        public bool IsDiary { get; set; }
        [MaxLength(100)] public string CreatedBy { get; set; }
        public DateTime CreatedOn { get; set; }
        public DateTime? CompletedOn { get; set; }
    }

    [Table("Notification")]
    public class Notification : Entity
    {
        [MaxLength(100), Indexed] public string UserLogin { get; set; }
        [MaxLength(300)] public string Message { get; set; }
        [MaxLength(12)] public string EntityType { get; set; }
        public int EntityId { get; set; }
        public bool IsRead { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("AppUser")]
    public class AppUser : Entity
    {
        [Unique, MaxLength(100)] public string LoginName { get; set; }
        [MaxLength(80)] public string DisplayName { get; set; }
        [MaxLength(120), NullableColumn] public string Email { get; set; }
        public bool Active { get; set; }
        public DateTime CreatedOn { get; set; }
    }

    [Table("UserRole")]
    public class UserRole : Entity
    {
        [References(typeof(AppUser)), Unique("ur")] public int UserId { get; set; }
        [MaxLength(24), Unique("ur")] public string Role { get; set; }
    }

    /// <summary>PBKDF2 password record, one per user. The salt is generated once per password and reused for verification.</summary>
    [Table("Credential")]
    public class Credential : Entity
    {
        [References(typeof(AppUser)), Unique] public int UserId { get; set; }
        [MaxLength(64)] public string Salt { get; set; }
        [MaxLength(88)] public string Hash { get; set; }
        public int Iterations { get; set; }
        public int FailedCount { get; set; }
        public DateTime? LockedUntil { get; set; }
        public bool MustChange { get; set; }
        public DateTime ChangedOn { get; set; }
    }

    /// <summary>Server-side session. Only the SHA-256 of the bearer token is stored.</summary>
    [Table("UserSession")]
    public class UserSession : Entity
    {
        [Unique, MaxLength(64)] public string TokenHash { get; set; }
        [References(typeof(AppUser)), Indexed] public int UserId { get; set; }
        public DateTime CreatedOn { get; set; }
        public DateTime LastSeen { get; set; }
        public DateTime ExpiresOn { get; set; }
        public bool LoggedOut { get; set; }
    }

    [Table("AuditEntry")]
    public class AuditEntry : Entity
    {
        [Indexed] public DateTime At { get; set; }
        [MaxLength(100), Indexed] public string UserLogin { get; set; }
        [MaxLength(40)] public string Action { get; set; }
        [MaxLength(16), Indexed] public string EntityType { get; set; }
        public int EntityId { get; set; }
        [MaxLength(10)] public string Outcome { get; set; }
        [MaxLength(400)] public string Detail { get; set; }
        [MaxLength(36)] public string Correlation { get; set; }
    }

    [Table("ConfigSetting")]
    public class ConfigSetting : Entity
    {
        [Unique, MaxLength(40)] public string Key { get; set; }
        [MaxLength(200)] public string Value { get; set; }
        [MaxLength(200)] public string Description { get; set; }
    }

    [Table("LookupValue")]
    public class LookupValue : Entity
    {
        [MaxLength(16), Unique("lv")] public string Category { get; set; }
        [MaxLength(16), Unique("lv")] public string Code { get; set; }
        [MaxLength(80)] public string Label { get; set; }
        public bool Active { get; set; }
    }

    [Table("JobRun")]
    public class JobRun : Entity
    {
        [MaxLength(30), Indexed] public string JobName { get; set; }
        public DateTime StartedOn { get; set; }
        public DateTime? FinishedOn { get; set; }
        [MaxLength(14)] public string Status { get; set; }
        public int Processed { get; set; }
        public int Failed { get; set; }
        [MaxLength(400), NullableColumn] public string Message { get; set; }
        public DateTime AsOfDate { get; set; }
        [MaxLength(100)] public string StartedBy { get; set; }
    }

    [Table("ErrorLog")]
    public class ErrorLog : Entity
    {
        public DateTime At { get; set; }
        [MaxLength(40)] public string Source { get; set; }
        [MaxLength(400)] public string Message { get; set; }
        [MaxLength(36)] public string Correlation { get; set; }
        [MaxLength(100)] public string UserLogin { get; set; }
    }

    [Table("Sequence")]
    public class Sequence : Entity
    {
        [Unique, MaxLength(12)] public string Name { get; set; }
        public int NextValue { get; set; }
    }

    /// <summary>One row identifying the datastore as the demo training store. Tools refuse any store without it.</summary>
    [Table("DemoMarker")]
    public class DemoMarker : Entity
    {
        [MaxLength(80)] public string Title { get; set; }
        public DateTime CreatedOn { get; set; }
        [MaxLength(200)] public string Note { get; set; }
    }

    public static class EntityCatalog
    {
        /// <summary>Creation order respects foreign keys.</summary>
        public static readonly Type[] All = new Type[]
        {
            typeof(DemoMarker), typeof(Sequence), typeof(AppUser), typeof(UserRole), typeof(Credential), typeof(UserSession), typeof(ConfigSetting), typeof(LookupValue),
            typeof(Customer), typeof(Property), typeof(Policy), typeof(Coverage), typeof(PolicyTransaction),
            typeof(RatingFactor), typeof(Moratorium), typeof(Referral),
            typeof(Claim), typeof(ClaimActivity), typeof(Reserve), typeof(ClaimPayment), typeof(Recovery),
            typeof(Invoice), typeof(BillingPayment), typeof(Refund), typeof(PaymentPlan), typeof(Commission),
            typeof(Treaty), typeof(Cession), typeof(Document), typeof(Template), typeof(Correspondence),
            typeof(TaskItem), typeof(Notification), typeof(AuditEntry), typeof(JobRun), typeof(ErrorLog)
        };
    }
}
