using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace NDFMS.Models;

public static class SchemaInfo
{
    public const int CurrentSchemaVersion = 2;
    public const string AppVersion = "2.2.0";
}

/// <summary>Common columns (Data Dictionary): GlobalID, CreatedAt, UpdatedAt, SyncStatus.</summary>
public abstract class SyncEntity
{
    public Guid GlobalID { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    [MaxLength(10)] public string SyncStatus { get; set; } = "Pending";
}

public interface ITenantEntity { int OrgID { get; set; } }

// ---------------- LEVEL 1 ----------------
[Table("Organizations")]
public class Organization : SyncEntity
{
    [Key] public int OrgID { get; set; }
    [MaxLength(150)] public string OrgName { get; set; } = "";
    [MaxLength(250)] public string? Address { get; set; }
    [MaxLength(30)] public string? ContactNo { get; set; }
    public decimal ApprovalThreshold { get; set; }
    [MaxLength(10)] public string Status { get; set; } = "Active";
    [MaxLength(10)] public string Currency { get; set; } = "PHP";
    [MaxLength(60)] public string TimeZoneLabel { get; set; } = "Asia/Manila";
    public int FiscalYearStartMonth { get; set; } = 1;
    public decimal LowBalanceWarnPct { get; set; } = 15.00m;
    public bool RequireExpenseAttachment { get; set; }
    public int NormalSlaDays { get; set; } = 3;
}

[Table("Roles")]
public class Role
{
    [Key] public int RoleID { get; set; }
    [MaxLength(50)] public string RoleName { get; set; } = "";
    public int HierarchyLevel { get; set; }
    [MaxLength(250)] public string? Description { get; set; }
}

// ---------------- USER MANAGEMENT ----------------
[Table("Users")]
public class User : SyncEntity
{
    [Key] public int UserID { get; set; }
    public int? OrgID { get; set; }
    public int RoleID { get; set; }
    [MaxLength(120)] public string FullName { get; set; } = "";
    [MaxLength(100)] public string UserName { get; set; } = "";
    [MaxLength(200)] public string PasswordHash { get; set; } = "";
    [MaxLength(10)] public string Status { get; set; } = "Active";
    public int FailedAttempts { get; set; }
    public DateTime? LastLogin { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public int? InvitedByUserID { get; set; }
    [MaxLength(64)] public string? RecoveryToken { get; set; }
    public DateTime? RecoveryTokenExpiresAt { get; set; }

    public Organization? Organization { get; set; }
    public Role? Role { get; set; }
}

[Table("AuditLogs")]
public class AuditLog
{
    [Key] public int LogID { get; set; }
    public int? OrgID { get; set; }
    public int? UserID { get; set; }
    [MaxLength(20)] public string Action { get; set; } = "";
    [MaxLength(50)] public string TableName { get; set; } = "";
    public int? RecordID { get; set; }
    [MaxLength(500)] public string? Details { get; set; }
    public DateTime LogDate { get; set; } = DateTime.Now;

    public User? User { get; set; }
    public Organization? Organization { get; set; }
}

[Table("SyncLogs")]
public class SyncLog
{
    [Key] public int SyncID { get; set; }
    public int? OrgID { get; set; }
    public int? StartedBy { get; set; }
    public DateTime SyncDate { get; set; } = DateTime.Now;
    public int RecordsPushed { get; set; }
    public int RecordsPulled { get; set; }
    [MaxLength(10)] public string Result { get; set; } = "Success";
    [MaxLength(1000)] public string? Message { get; set; }

    public User? StartedByUser { get; set; }
    public Organization? Organization { get; set; }
}

// ---------------- LEVEL 3 - FINANCE ----------------
[Table("Donors")]
public class Donor : SyncEntity, ITenantEntity
{
    [Key] public int DonorID { get; set; }
    public int OrgID { get; set; }
    [MaxLength(15)] public string DonorType { get; set; } = "Individual";
    [MaxLength(150)] public string DonorName { get; set; } = "";
    [MaxLength(30)] public string? ContactNo { get; set; }
    [MaxLength(120)] public string? Email { get; set; }
    [MaxLength(250)] public string? Address { get; set; }
    [MaxLength(10)] public string Status { get; set; } = "Active";
}

[Table("Donations")]
public class Donation : SyncEntity, ITenantEntity
{
    [Key] public int DonationID { get; set; }
    public int OrgID { get; set; }
    [MaxLength(20)] public string ReferenceNo { get; set; } = "";
    public int DonorID { get; set; }
    public int RecordedBy { get; set; }
    public decimal Amount { get; set; }
    public DateTime DonationDate { get; set; }
    [MaxLength(10)] public string Classification { get; set; } = "General";
    public int? DesignatedProgramID { get; set; }
    [MaxLength(10)] public string Status { get; set; } = "Recorded";
    [MaxLength(250)] public string? VoidReason { get; set; }
    [MaxLength(250)] public string? Remarks { get; set; }

    public Donor? Donor { get; set; }
    public Program? DesignatedProgram { get; set; }
    public User? RecordedByUser { get; set; }
}

[Table("Programs")]
public class Program : SyncEntity, ITenantEntity
{
    [Key] public int ProgramID { get; set; }
    public int OrgID { get; set; }
    [MaxLength(20)] public string ProgramCode { get; set; } = "";
    [MaxLength(150)] public string ProgramName { get; set; } = "";
    [MaxLength(500)] public string? Description { get; set; }
    public DateTime StartDate { get; set; } = DateTime.Today;
    public DateTime? EndDate { get; set; }
    [MaxLength(10)] public string Status { get; set; } = "Active";
}

[Table("FundAllocations")]
public class FundAllocation : SyncEntity, ITenantEntity
{
    [Key] public int AllocationID { get; set; }
    public int OrgID { get; set; }
    public int DonationID { get; set; }
    public int ProgramID { get; set; }
    public int AllocatedBy { get; set; }
    public decimal AllocatedAmount { get; set; }
    public DateTime AllocationDate { get; set; } = DateTime.Today;
    [MaxLength(10)] public string AllocationType { get; set; } = "Manual";
    [MaxLength(10)] public string Status { get; set; } = "Active";
    [MaxLength(250)] public string? ReverseReason { get; set; }

    public Donation? Donation { get; set; }
    public Program? Program { get; set; }
    public User? AllocatedByUser { get; set; }
}

[Table("Disbursements")]
public class Disbursement : SyncEntity, ITenantEntity
{
    [Key] public int DisbursementID { get; set; }
    public int OrgID { get; set; }
    public int RequestID { get; set; }
    public int ReleasedBy { get; set; }
    public decimal Amount { get; set; }
    public DateTime DisbursementDate { get; set; } = DateTime.Today;
    [MaxLength(30)] public string VoucherNo { get; set; } = "";
    [MaxLength(250)] public string? Remarks { get; set; }
    [MaxLength(30)] public string PaymentMethod { get; set; } = "Cash";
    [MaxLength(80)] public string? PaymentReference { get; set; }
    [MaxLength(120)] public string? PayeeName { get; set; }
    public bool IsPartial { get; set; }

    public ExpenseRequest? Request { get; set; }
    public User? ReleasedByUser { get; set; }
}

// ---------------- LEVEL 2/3/4 ----------------
[Table("ProgramCoordinators")]
public class ProgramCoordinator : SyncEntity, ITenantEntity
{
    [Key] public int AssignmentID { get; set; }
    public int OrgID { get; set; }
    public int ProgramID { get; set; }
    public int UserID { get; set; }
    public int AssignedBy { get; set; }
    public DateTime DateAssigned { get; set; } = DateTime.Today;
    [MaxLength(10)] public string Status { get; set; } = "Active";

    public Program? Program { get; set; }
    public User? User { get; set; }
    public User? AssignedByUser { get; set; }
}

[Table("ExpenseCategories")]
public class ExpenseCategory : SyncEntity, ITenantEntity
{
    [Key] public int CategoryID { get; set; }
    public int OrgID { get; set; }
    [MaxLength(80)] public string CategoryName { get; set; } = "";
    [MaxLength(250)] public string? Description { get; set; }
    [MaxLength(10)] public string Status { get; set; } = "Active";
}

[Table("ExpenseRequests")]
public class ExpenseRequest : SyncEntity, ITenantEntity
{
    [Key] public int RequestID { get; set; }
    public int OrgID { get; set; }
    [MaxLength(20)] public string RequestNo { get; set; } = "";
    public int ProgramID { get; set; }
    public int CategoryID { get; set; }
    public int RequestedBy { get; set; }
    public decimal Amount { get; set; }
    [MaxLength(500)] public string Purpose { get; set; } = "";
    public DateTime DateRequested { get; set; } = DateTime.Today;
    public int RequiredApprovals { get; set; } = 1;
    [MaxLength(20)] public string Status { get; set; } = "Pending";
    [MaxLength(200)] public string? AttachmentName { get; set; }
    [MaxLength(500)] public string? AttachmentPath { get; set; }
    [MaxLength(500)] public string? RevisionNotes { get; set; }

    public Program? Program { get; set; }
    public ExpenseCategory? Category { get; set; }
    public User? RequestedByUser { get; set; }
}

[Table("ExpenseApprovals")]
public class ExpenseApproval : SyncEntity, ITenantEntity
{
    [Key] public int ApprovalID { get; set; }
    public int OrgID { get; set; }
    public int RequestID { get; set; }
    public int ApproverID { get; set; }
    public int StepNo { get; set; }
    [MaxLength(10)] public string Decision { get; set; } = "Approved";
    public DateTime DecisionDate { get; set; } = DateTime.Now;
    [MaxLength(500)] public string? Remarks { get; set; }

    public ExpenseRequest? Request { get; set; }
    public User? Approver { get; set; }
}

[Table("ExpenseLiquidations")]
public class ExpenseLiquidation : SyncEntity, ITenantEntity
{
    [Key] public int LiquidationID { get; set; }
    public int OrgID { get; set; }
    public int RequestID { get; set; }
    public int SubmittedBy { get; set; }
    public int? ReviewedBy { get; set; }
    [MaxLength(20)] public string LiquidationNo { get; set; } = "";
    public decimal DisbursedAmount { get; set; }
    public decimal ActualSpent { get; set; }
    public decimal UnusedAmount { get; set; }
    [MaxLength(50)] public string ReturnMethod { get; set; } = "Returned to Fund";
    [MaxLength(500)] public string? ExpenseBreakdown { get; set; }
    [MaxLength(500)] public string? SettlementNotes { get; set; }
    [MaxLength(200)] public string? ReceiptName { get; set; }
    [MaxLength(500)] public string? ReceiptPath { get; set; }
    [MaxLength(25)] public string Status { get; set; } = "Submitted";
    public DateTime DateSubmitted { get; set; } = DateTime.Today;
    public DateTime? ReviewedDate { get; set; }
    [MaxLength(500)] public string? ReviewerRemarks { get; set; }

    public ExpenseRequest? Request { get; set; }
    public User? SubmittedByUser { get; set; }
    public User? ReviewedByUser { get; set; }
}

[Table("ThresholdHistories")]
public class ThresholdHistory : SyncEntity, ITenantEntity
{
    [Key] public int HistoryID { get; set; }
    public int OrgID { get; set; }
    public int ChangedBy { get; set; }
    public decimal OldThreshold { get; set; }
    public decimal NewThreshold { get; set; }
    [MaxLength(300)] public string Reason { get; set; } = "";
    public DateTime ChangedAt { get; set; } = DateTime.Now;

    public Organization? Organization { get; set; }
    public User? ChangedByUser { get; set; }
}

[Table("SyncQueue")]
public class SyncQueueItem
{
    [Key] public int QueueID { get; set; }
    public Guid OperationGuid { get; set; } = Guid.NewGuid();
    public int? OrgID { get; set; }
    [MaxLength(50)] public string EntityType { get; set; } = "";
    public Guid EntityGlobalID { get; set; }
    [MaxLength(60)] public string EntityKey { get; set; } = "";
    [MaxLength(15)] public string OperationType { get; set; } = "Upsert";
    [MaxLength(15)] public string SyncStatus { get; set; } = "Pending";
    public int RetryCount { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

[Table("ProcessedSyncOps")]
public class ProcessedSyncOp
{
    [Key] public int OpID { get; set; }
    public Guid OperationGuid { get; set; }
    [MaxLength(50)] public string TableName { get; set; } = "";
    [MaxLength(60)] public string RecordKey { get; set; } = "";
    public DateTime ProcessedAt { get; set; } = DateTime.Now;
}

[Table("BackupHistory")]
public class BackupHistoryRecord
{
    [Key] public int BackupID { get; set; }
    [MaxLength(200)] public string FileName { get; set; } = "";
    [MaxLength(40)] public string DbType { get; set; } = "Local SQLite";
    [MaxLength(120)] public string CreatedByUser { get; set; } = "";
    public int SchemaVersion { get; set; } = SchemaInfo.CurrentSchemaVersion;
    public long FileSizeBytes { get; set; }
    [MaxLength(64)] public string Sha256Checksum { get; set; } = "";
    [MaxLength(250)] public string VerificationResult { get; set; } = "";
    [MaxLength(500)] public string Location { get; set; } = "";
    public bool Succeeded { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

[Table("SchemaMetadata")]
public class SchemaMetadata
{
    [Key][MaxLength(60)] public string Key { get; set; } = "";
    [MaxLength(200)] public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public static class Roles
{
    public const int SuperAdmin = 1, Administrator = 2, FinanceOfficer = 3, ApprovingOfficer = 4, ProgramCoordinator = 5;
    public static string Name(int id) => id switch
    {
        1 => "Super Admin", 2 => "Administrator", 3 => "Finance Officer", 4 => "Approving Officer", 5 => "Program Coordinator", _ => "?"
    };
    public static int Level(int id) => id switch { 1 => 1, 2 => 2, 3 => 3, 4 => 3, 5 => 4, _ => 9 };
}
