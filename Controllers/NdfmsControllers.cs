using NDFMS.Infrastructure;
using NDFMS.Models;
using NDFMS.Services;

namespace NDFMS.Controllers;

public sealed record ControllerResult(bool Ok, string Message, ErrorCategory? Category = null);
public sealed record ControllerResult<T>(bool Ok, string Message, T? Data, ErrorCategory? Category = null);

public abstract class NdfmsControllerBase
{
    protected static ControllerResult TryRun(Action action, string operationName, string? successMessage = null)
    {
        try
        {
            action();
            return new ControllerResult(true, successMessage ?? $"{operationName} completed successfully.");
        }
        catch (SessionRevokedException) { throw; }
        catch (Exception ex)
        {
            return new ControllerResult(false, ErrorHandler.ToUserMessage(ex, operationName), ErrorHandler.Categorize(ex));
        }
    }

    protected static ControllerResult<T> TryRun<T>(Func<T> func, string operationName, string? successMessage = null)
    {
        try
        {
            var data = func();
            return new ControllerResult<T>(true, successMessage ?? $"{operationName} completed successfully.", data);
        }
        catch (SessionRevokedException) { throw; }
        catch (Exception ex)
        {
            return new ControllerResult<T>(false, ErrorHandler.ToUserMessage(ex, operationName), default, ErrorHandler.Categorize(ex));
        }
    }
}

public sealed class AuthController : NdfmsControllerBase
{
    public ControllerResult Login(string userName, string password)
        => TryRun(() => AuthService.Login(userName, password), "Sign In", "Signed in successfully.");

    public void Logout() => AuthService.Logout();

    public ControllerResult ChangePassword(string oldPassword, string newPassword, string confirmPassword)
        => TryRun(() => AuthService.ChangePassword(oldPassword, newPassword, confirmPassword),
            "Change Password", "Password updated successfully.");

    public ControllerResult<List<AuthService.LoginHistoryRow>> GetLoginHistory(int? targetUserId = null, int take = 50)
        => TryRun(() => AuthService.LoginHistory(targetUserId, take), "Load Login History");

    public ControllerResult<(string Token, DateTime ExpiresAt)> GenerateRecoveryToken(int targetUserId)
        => TryRun(() => AuthService.GenerateRecoveryToken(targetUserId), "Generate Recovery Token", "One-time recovery token generated.");

    public ControllerResult ResetWithRecoveryToken(string userName, string token, string newPassword, string confirmPassword)
        => TryRun(() => AuthService.ResetWithRecoveryToken(userName, token, newPassword, confirmPassword),
            "Account Recovery", "Password has been reset successfully. You may now sign in.");

    public ControllerResult RegisterNewNgo(string orgName, string? address, string? contactNo,
        string fullName, string userName, string password, string confirmPassword)
        => TryRun(() => RegisterService.RegisterNewNgo(orgName, address, contactNo, fullName, userName, password, confirmPassword),
            "Register NGO", "Organization and Administrator account registered.");

    public ControllerResult RegisterStaff(int orgId, int roleId, string fullName, string userName,
        string password, string confirmPassword)
        => TryRun(() => RegisterService.RegisterStaff(orgId, roleId, fullName, userName, password, confirmPassword),
            "Register Staff", "Account created as Inactive. Ask your Organization Administrator to activate your account.");
}

public sealed class AdminController : NdfmsControllerBase
{
    public ControllerResult<AdminService.PlatformHealthInfo> GetPlatformHealth()
        => TryRun(AdminService.PlatformHealthSummary, "Load Platform Health");

    public ControllerResult<List<OrgService.OrgHealthRow>> ListOrgHealth()
        => TryRun(OrgService.ListHealthSummary, "Load NGO Health Matrix");

    public ControllerResult<OrgService.OrgSuspensionImpact> GetSuspensionPreview(int orgId)
        => TryRun(() => OrgService.SuspensionPreview(orgId), "Load Suspension Impact");

    public ControllerResult<Organization> CreateOrganization(string name, string? address, string? contactNo,
        string? adminName = null, string? adminUser = null, string? adminPw = null)
        => TryRun(() => !string.IsNullOrWhiteSpace(adminUser) || !string.IsNullOrWhiteSpace(adminName)
                ? OrgService.SaveWithAdmin(name, address, contactNo, adminName, adminUser, adminPw)
                : OrgService.Save(null, name, address, contactNo),
            "Create Organization", $"Organization '{name}' created.");

    public ControllerResult<Organization> UpdateOrganization(int orgId, string name, string? address, string? contactNo)
        => TryRun(() => OrgService.Save(orgId, name, address, contactNo),
            "Update Organization", "Organization updated.");

    public ControllerResult SetOrganizationStatus(int orgId, string newStatus, string reason)
        => TryRun(() => OrgService.SetStatus(orgId, newStatus, reason),
            "Change Organization Status", $"Organization status changed to '{newStatus}'.");

    public ControllerResult ExportOrgDataPackage(int orgId, string destPath)
        => TryRun(() => OrgService.ExportOrgDataPackage(orgId, destPath),
            "Export Organization Data", "Organization archival package exported.");

    public ControllerResult<Organization> GetMyOrg()
        => TryRun(AdminService.MyOrg, "Load Organization Settings");

    public ControllerResult<Organization> UpdateOrgProfile(string name, string? address, string? contactNo)
        => TryRun(() => AdminService.UpdateOrgProfile(name, address, contactNo),
            "Save Organization Profile", "Organization profile saved.");

    public ControllerResult<Organization> UpdateOrgSettings(string currency, string timeZoneLabel, int fiscalStartMonth,
        decimal lowBalanceWarnPct, bool requireExpenseAttachment, int normalSlaDays)
        => TryRun(() => AdminService.UpdateOrgSettings(currency, timeZoneLabel, fiscalStartMonth,
                lowBalanceWarnPct, requireExpenseAttachment, normalSlaDays),
            "Save Organization Settings", "Organization operational settings saved.");

    public ControllerResult SetThreshold(decimal threshold, string reason)
        => TryRun(() => AdminService.SetThreshold(threshold, reason),
            "Update Approval Threshold", $"Approval threshold updated to {Fmt.Peso(threshold)}.");

    public ControllerResult<List<AdminService.ThresholdHistoryRow>> GetThresholdHistory()
        => TryRun(AdminService.ThresholdHistoryList, "Load Threshold History");

    public ControllerResult<List<UserService.UserRow>> ListUsers()
        => TryRun(UserService.List, "Load Users");

    public ControllerResult InviteStaff(int roleId, string fullName, string userName, string tempPassword)
        => TryRun(() => UserService.InviteStaff(roleId, fullName, userName, tempPassword),
            "Invite Staff", $"Staff member '{fullName}' invited and activated.");

    public ControllerResult SaveUser(int? userId, int? orgId, int roleId, string fullName, string userName, string? password = null)
        => TryRun(() => UserService.Save(userId, orgId, roleId, fullName, userName, password),
            userId == null ? "Create User" : "Update User", $"Account '{userName}' saved.");

    public ControllerResult SetUserStatus(int userId, string status)
        => TryRun(() => UserService.SetStatus(userId, status), "Update User Status", $"User status updated to {status}.");

    public ControllerResult UnlockUser(int userId)
        => TryRun(() => UserService.Unlock(userId), "Unlock Account", "User account unlocked.");

    public ControllerResult ResetUserPassword(int userId, string newPassword)
        => TryRun(() => UserService.ResetPassword(userId, newPassword), "Reset Password", "User password reset.");

    public ControllerResult<UserService.UserActivityDetail> GetUserActivity(int userId)
        => TryRun(() => UserService.GetAccountActivity(userId), "Load Account Activity");

    public ControllerResult<AdminService.AssignmentImpactInfo> GetAssignmentRemovalImpact(int assignmentId)
        => TryRun(() => AdminService.AssignmentRemovalImpact(assignmentId), "Check Assignment Impact");

    public ControllerResult RemoveAssignment(int assignmentId, string? decisionNote = null)
        => TryRun(() => AdminService.RemoveAssignment(assignmentId, decisionNote),
            "Remove Coordinator Assignment", "Coordinator assignment removed.");

    public ControllerResult AssignCoordinators(int userId, IReadOnlyCollection<int> programIds)
        => TryRun(() => AdminService.AssignMultiple(programIds, userId),
            "Assign Coordinators", "Coordinator assignments saved.");

    public ControllerResult SaveCategory(int? categoryId, string name, string? description = null)
        => TryRun(() => AdminService.SaveCategory(categoryId, name, description),
            "Save Expense Category", "Expense category saved.");
}

public sealed class FinanceController : NdfmsControllerBase
{
    public ControllerResult<List<DonorService.DonorRow>> FindDuplicateDonors(string name, string? contactNo, string? email, int? excludeDonorId = null)
        => TryRun(() => DonorService.FindPotentialDuplicates(name, contactNo, email, excludeDonorId), "Check Donor Duplicates");

    public ControllerResult<DonorService.DonorProfileDetail> GetDonorProfile(int donorId)
        => TryRun(() => DonorService.GetProfile(donorId), "Load Donor Profile");

    public ControllerResult MergeDonors(int keepDonorId, int duplicateDonorId, string reason)
        => TryRun(() => DonorService.MergeDonors(keepDonorId, duplicateDonorId, reason),
            "Merge Donors", "Duplicate donor profile merged cleanly.");

    public ControllerResult<Donor> SaveDonor(int? donorId, string type, string name, string? contactNo, string? email, string? address)
        => TryRun(() => DonorService.Save(donorId, type, name, contactNo, email, address),
            "Save Donor", $"Donor '{name}' saved.");

    public ControllerResult<Donation> RecordDonation(int donorId, decimal amount, DateTime date, string classification, int? programId, string? remarks)
        => TryRun(() => DonationService.Record(donorId, amount, date, classification, programId, remarks),
            "Record Donation", "Cash donation recorded.");

    public ControllerResult VoidDonation(int donationId, string reason)
        => TryRun(() => DonationService.Void(donationId, reason),
            "Void Donation", "Donation voided.");

    public ControllerResult<Donation> CorrectDonation(int originalDonationId, string voidReason, int donorId,
        decimal newAmount, DateTime newDate, string newClassification, int? newProgramId, string? newRemarks)
        => TryRun(() => DonationService.CorrectByVoidAndRerecord(originalDonationId, voidReason, donorId, newAmount, newDate, newClassification, newProgramId, newRemarks),
            "Correct Donation", "Original donation voided and corrected entry recorded.");

    public ControllerResult<ProgramService.PreClosureSnapshot> GetPreClosureSnapshot(int programId)
        => TryRun(() => ProgramService.GetPreClosureSnapshot(programId), "Load Program Closure Snapshot");

    public ControllerResult<List<AdminService.AuditRow>> GetProgramHistory(int programId)
        => TryRun(() => ProgramService.GetLifecycleHistory(programId), "Load Program Lifecycle History");

    public ControllerResult<Models.Program> SaveProgram(int? programId, string code, string name, string? description, DateTime startDate, DateTime? endDate)
        => TryRun(() => ProgramService.Save(programId, code, name, description, startDate, endDate),
            "Save Program", $"Program '{name}' saved.");

    public ControllerResult CloseProgram(int programId)
        => TryRun(() => ProgramService.SetStatus(programId, "Closed"), "Close Program", "Program closed.");

    public ControllerResult ReopenProgram(int programId, string reason)
        => TryRun(() => ProgramService.SetStatus(programId, "Active"), "Reopen Program", "Program reopened.");

    public ControllerResult<FundAllocation> AllocateGeneral(int donationId, int programId, decimal amount)
        => TryRun(() => AllocationService.AllocateGeneral(donationId, programId, amount),
            "Allocate Funds", "General funds allocated to program.");

    public ControllerResult ReverseAllocation(int allocationId, string reason, DateTime? expectedUpdatedAt = null)
        => TryRun(() => AllocationService.Reverse(allocationId, reason, expectedUpdatedAt),
            "Reverse Allocation", "Allocation reversed.");

    public ControllerResult<Disbursement> Disburse(int requestId, string voucherNo, string? remarks,
        DateTime? expectedUpdatedAt = null, decimal? amountToRelease = null,
        string paymentMethod = "Cash", string? paymentReference = null, string? payeeName = null)
        => TryRun(() => ExpenseService.Disburse(requestId, voucherNo, remarks, expectedUpdatedAt, amountToRelease, paymentMethod, paymentReference, payeeName),
            "Release Disbursement", $"Disbursement voucher {voucherNo} released.");

    public ControllerResult<FinancialLedgerService.LedgerResult> GetLedger(DateTime? from = null, DateTime? to = null, int? programId = null, string? entryType = null, string? search = null)
        => TryRun(() => FinancialLedgerService.GetLedger(from, to, programId, entryType, search), "Load Transaction Ledger");

    public ControllerResult<ReconciliationService.ReconciliationReport> VerifyReconciliation()
        => TryRun(ReconciliationService.Reconcile, "Financial Reconciliation");
}

public sealed class WorkflowController : NdfmsControllerBase
{
    public ControllerResult<ExpenseRequest> SaveDraft(int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null)
        => TryRun(() => ExpenseService.SaveDraft(null, programId, categoryId, amount, purpose, attachmentName, attachmentPath),
            "Save Expense Draft", "Expense request saved as Draft.");

    public ControllerResult<ExpenseRequest> Submit(int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null)
        => TryRun(() => ExpenseService.Submit(programId, categoryId, amount, purpose, attachmentName, attachmentPath),
            "Submit Expense Request", "Expense request submitted for approval.");

    public ControllerResult UpdatePending(int requestId, int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null, bool submitNow = false, DateTime? expectedUpdatedAt = null)
        => TryRun(() => ExpenseService.UpdatePending(requestId, programId, categoryId, amount, purpose, attachmentName, attachmentPath, submitNow, expectedUpdatedAt),
            "Update Expense Request", submitNow ? "Expense request submitted." : "Expense request updated.");

    public ControllerResult CancelPending(int requestId, string reason)
        => TryRun(() => ExpenseService.CancelPending(requestId, reason),
            "Cancel Expense Request", "Expense request cancelled.");

    public ControllerResult Decide(int requestId, bool approve, string? remarks, bool returnForRevision = false, DateTime? expectedUpdatedAt = null)
        => TryRun(() => ExpenseService.Decide(requestId, approve, remarks, returnForRevision, expectedUpdatedAt),
            "Review Expense Request",
            approve ? "Decision recorded." : returnForRevision ? "Request returned for revision." : "Request rejected.");
}

public sealed class LiquidationController : NdfmsControllerBase
{
    public ControllerResult<string> NextLiquidationNo()
        => TryRun(LiquidationService.NextLiquidationNo, "Generate Liquidation Number");

    public ControllerResult<List<LiquidationService.LiquidationRow>> List(string? status = null, int? programId = null, bool onlyMine = false)
        => TryRun(() => LiquidationService.List(status, programId, onlyMine), "Load Expense Liquidations");

    public ControllerResult<List<ExpenseService.RequestRow>> EligibleRequests()
        => TryRun(LiquidationService.EligibleDisbursedRequests, "Load Disbursed Requests");

    public ControllerResult<ExpenseLiquidation> Submit(int requestId, decimal actualSpent, string expenseBreakdown,
        string returnMethod = "Returned to Fund", string? settlementNotes = null,
        string? receiptName = null, string? receiptPath = null, bool saveAsDraft = false)
        => TryRun(() => LiquidationService.Submit(requestId, actualSpent, expenseBreakdown, returnMethod,
                settlementNotes, receiptName, receiptPath, saveAsDraft),
            "Submit Liquidation", saveAsDraft ? "Liquidation saved as Draft." : "Liquidation submitted for Finance verification.");

    public ControllerResult Review(int liquidationId, bool verify, string? reviewNotes, DateTime? expectedUpdatedAt = null)
        => TryRun(() => LiquidationService.Review(liquidationId, verify, reviewNotes, expectedUpdatedAt),
            "Review Liquidation", verify ? "Expense liquidation verified." : "Liquidation returned for revision.");
}

public sealed class SyncBackupController : NdfmsControllerBase
{
    public ControllerResult<SyncService.SyncOutcome> RunSync()
        => TryRun(() => SyncService.SyncNow(), "Cloud Sync");

    public ControllerResult<List<SyncService.DeepParityRow>> CompareDeepParity()
        => TryRun(SyncService.CompareLocalAndCloudDeepParity, "Deep Cloud Parity Check");

    public ControllerResult<List<SyncService.CloudParityRow>> CompareParity()
        => TryRun(SyncService.CompareLocalAndCloudParity, "Cloud Parity Check");

    public ControllerResult<(bool Valid, string Summary)> VerifyBackup(string filePath)
        => TryRun(() => SyncService.VerifyBackupFile(filePath), "Verify Backup");

    public ControllerResult<SyncService.RestorePreviewInfo> GetRestorePreview(string filePath)
        => TryRun(() => SyncService.GetRestorePreview(filePath), "Load Restore Preview");

    public ControllerResult<(bool Passed, string Report)> TestRestore(string filePath)
        => TryRun(() => SyncService.TestRestoreBackup(filePath), "Test Backup Restore");

    public ControllerResult BackupTo(string destPath)
        => TryRun(() => SyncService.BackupTo(destPath), "Create Database Backup", "Database backup saved and verified.");

    public ControllerResult RestoreFrom(string sourcePath)
        => TryRun(() => SyncService.RestoreFrom(sourcePath), "Restore Database", "Database restored and verified.");

    public ControllerResult RollbackLastSnapshot()
        => TryRun(SyncService.RollbackLastSnapshot, "Rollback Snapshot", "Rolled back to safety snapshot.");

    public ControllerResult<List<SyncService.BackupHistoryRow>> ListBackupHistory()
        => TryRun(SyncService.ListBackupHistory, "Load Backup History");
}
