using Microsoft.EntityFrameworkCore;
using NDFMS.Data;
using NDFMS.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NDFMS.Services;

/// <summary>A broken business rule. The message is shown to the user.</summary>
public class BusinessException(string message) : Exception(message);

/// <summary>Raised when an open user session is invalidated by org suspension, user lock/deactivation, or role change.</summary>
public class SessionRevokedException(string message) : UnauthorizedAccessException(message);

public static class Session
{
    public static int UserID { get; private set; }
    public static string FullName { get; private set; } = "";
    public static string UserName { get; private set; } = "";
    public static int RoleID { get; private set; }
    public static int Level => Roles.Level(RoleID);
    public static string RoleName => Roles.Name(RoleID);
    public static int? OrgID { get; private set; }
    public static string OrgName { get; private set; } = "";
    public static DateTime? StartedAt { get; private set; }
    public static bool IsLoggedIn => UserID > 0;

    public static void Start(User u, string orgName)
    {
        UserID = u.UserID; FullName = u.FullName; UserName = u.UserName; RoleID = u.RoleID;
        OrgID = u.OrgID; OrgName = orgName; StartedAt = DateTime.Now;
    }
    public static void End() { UserID = 0; FullName = UserName = OrgName = ""; RoleID = 0; OrgID = null; StartedAt = null; }
    public static void Rename(string fullName) => FullName = fullName;
    public static void RenameOrg(string orgName) => OrgName = orgName;
    public static void RefreshRole(int roleId) => RoleID = roleId;
}

public static class Db
{
    /// <summary>Local (SQLite) context filtered to the signed-in user's NGO (Super Admin: unfiltered).</summary>
    public static AppDbContext Open() => new(DbMode.Local, Session.OrgID);
    public static AppDbContext Unfiltered() => new(DbMode.Local, null);
}

public enum Permission
{
    ManageOrganizations,
    ExportOrgData,
    ManageAdmins,
    ManageOrgProfile,
    ManageOrgSettings,
    ManageUsers,
    AssignCoordinators,
    ManageThreshold,
    ManageCategories,
    ManageDonors,
    ViewDonors,
    RecordDonations,
    VoidDonations,
    ManagePrograms,
    ViewProgramBalances,
    AllocateFunds,
    ReverseAllocations,
    SubmitExpenseRequests,
    ApproveExpenseRequests,
    DisburseFunds,
    SubmitLiquidations,
    ReviewLiquidations,
    ViewFinancialLedger,
    ViewReconciliation,
    ViewReports,
    ExportReports,
    ViewAuditLogs,
    RunSync,
    ManageBackups,
    RestoreBackups
}

public static class Rbac
{
    public record PermissionMeta(Permission Permission, string Module, string Description);
    public record RbacCapabilityRow(string Capability, string Module, string SuperAdmin, string Administrator, string FinanceOfficer, string ApprovingOfficer, string ProgramCoordinator);

    static readonly IReadOnlyDictionary<int, HashSet<Permission>> _matrix = new Dictionary<int, HashSet<Permission>>
    {
        [Roles.SuperAdmin] =
        [
            Permission.ManageOrganizations, Permission.ExportOrgData, Permission.ManageAdmins,
            Permission.ViewAuditLogs, Permission.RunSync, Permission.ManageBackups, Permission.RestoreBackups
        ],
        [Roles.Administrator] =
        [
            Permission.ManageOrgProfile, Permission.ManageOrgSettings, Permission.ManageUsers,
            Permission.AssignCoordinators, Permission.ManageThreshold, Permission.ManageCategories,
            Permission.ViewDonors, Permission.ViewProgramBalances, Permission.ViewAuditLogs,
            Permission.RunSync, Permission.ManageBackups
        ],
        [Roles.FinanceOfficer] =
        [
            Permission.ManageDonors, Permission.ViewDonors, Permission.RecordDonations, Permission.VoidDonations,
            Permission.ManagePrograms, Permission.ViewProgramBalances, Permission.AllocateFunds, Permission.ReverseAllocations,
            Permission.DisburseFunds, Permission.ReviewLiquidations, Permission.ViewFinancialLedger,
            Permission.ViewReconciliation, Permission.ViewReports, Permission.ExportReports
        ],
        [Roles.ApprovingOfficer] =
        [
            Permission.ViewDonors, Permission.ViewProgramBalances, Permission.ApproveExpenseRequests,
            Permission.ViewFinancialLedger, Permission.ViewReconciliation, Permission.ViewReports, Permission.ExportReports
        ],
        [Roles.ProgramCoordinator] =
        [
            Permission.ViewProgramBalances, Permission.SubmitExpenseRequests, Permission.SubmitLiquidations
        ]
    };

    static readonly List<PermissionMeta> _definitions =
    [
        new(Permission.ManageOrganizations, "Platform", "Create, edit, suspend, deactivate, archive NGOs"),
        new(Permission.ExportOrgData, "Platform", "Export organization archival packages"),
        new(Permission.ManageAdmins, "Platform", "Create, unlock, reset & manage NGO Admins"),
        new(Permission.ManageOrgProfile, "Organization", "Edit NGO profile name, address, and contact"),
        new(Permission.ManageOrgSettings, "Organization", "Configure currency, timezone, fiscal & SLA settings"),
        new(Permission.ManageUsers, "Administration", "Invite, activate, edit & unlock NGO staff"),
        new(Permission.AssignCoordinators, "Administration", "Assign or remove Program Coordinators"),
        new(Permission.ManageThreshold, "Administration", "Set dual-approval threshold with audit reason"),
        new(Permission.ManageCategories, "Administration", "Manage expense categories & descriptions"),
        new(Permission.ManageDonors, "Finance", "Create, edit, merge & deactivate donors"),
        new(Permission.ViewDonors, "Finance", "View donor registry & contribution profiles"),
        new(Permission.RecordDonations, "Finance", "Record cash donations & correction re-entries"),
        new(Permission.VoidDonations, "Finance", "Void donations with unused-fund checks"),
        new(Permission.ManagePrograms, "Finance", "Create, edit, close & reopen programs"),
        new(Permission.ViewProgramBalances, "Programs", "View program balances & closure blockers"),
        new(Permission.AllocateFunds, "Finance", "Allocate General pool donations to programs"),
        new(Permission.ReverseAllocations, "Finance", "Reverse unused General fund allocations"),
        new(Permission.SubmitExpenseRequests, "Workflow", "Save drafts, submit, edit & resubmit requests"),
        new(Permission.ApproveExpenseRequests, "Approvals", "Approve, return for revision, or reject requests"),
        new(Permission.DisburseFunds, "Finance", "Release partial or full disbursements & vouchers"),
        new(Permission.SubmitLiquidations, "Workflow", "Submit post-disbursement expense liquidations"),
        new(Permission.ReviewLiquidations, "Finance", "Verify or return expense liquidations"),
        new(Permission.ViewFinancialLedger, "Finance", "View unified financial transaction ledger"),
        new(Permission.ViewReconciliation, "Finance", "Verify fund balance & cash reconciliation"),
        new(Permission.ViewReports, "Reports", "View analytical dashboards & financial reports"),
        new(Permission.ExportReports, "Reports", "Export PDF reports, vouchers & board packs"),
        new(Permission.ViewAuditLogs, "Security", "Inspect immutable audit logs & failed logins"),
        new(Permission.RunSync, "Sync", "Run local/cloud sync & deep parity checks"),
        new(Permission.ManageBackups, "Backup", "Create, schedule & verify SQLite backups"),
        new(Permission.RestoreBackups, "Backup", "Preview, test-restore & restore backups")
    ];

    public static bool Can(int roleId, Permission p) => _matrix.TryGetValue(roleId, out var set) && set.Contains(p);

    public static IReadOnlyCollection<Permission> PermissionsFor(int roleId)
        => _matrix.TryGetValue(roleId, out var set) ? set : Array.Empty<Permission>();

    public static int DefinedPermissionCount => _definitions.Count;

    /// <summary>Generated directly from the same Permission definitions enforced by Guard.Require.</summary>
    public static List<RbacCapabilityRow> MatrixSummary()
    {
        static string Flag(int roleId, Permission p) => Can(roleId, p) ? "Allowed" : "No Access";
        return _definitions.Select(d => new RbacCapabilityRow(
            $"{d.Permission} — {d.Description}",
            d.Module,
            Flag(Roles.SuperAdmin, d.Permission),
            Flag(Roles.Administrator, d.Permission),
            Flag(Roles.FinanceOfficer, d.Permission),
            Flag(Roles.ApprovingOfficer, d.Permission),
            Flag(Roles.ProgramCoordinator, d.Permission))).ToList();
    }
}

/// <summary>Back end re-checks live user/org session validity, role permission matrix, and OrgID on every action.</summary>
public static class Guard
{
    public static void VerifyLiveSession()
    {
        if (!Session.IsLoggedIn)
            throw new UnauthorizedAccessException("Your session has ended. Please log in again.");

        using var db = Db.Unfiltered();
        var user = db.Users.AsNoTracking().Include(u => u.Organization)
            .FirstOrDefault(u => u.UserID == Session.UserID);

        if (user == null || user.Status != "Active")
        {
            var reason = user?.Status == "Locked" ? "locked" : "deactivated";
            Session.End();
            throw new SessionRevokedException($"Session terminated: your user account has been {reason}. Please contact your Administrator.");
        }

        if (user.OrgID != null && user.Organization?.Status != "Active")
        {
            var st = user.Organization?.Status ?? "Inactive";
            Session.End();
            throw new SessionRevokedException($"Session terminated: your organization is currently {st}. Operations are suspended.");
        }

        if (user.RoleID != Session.RoleID)
            Session.RefreshRole(user.RoleID);

        if (user.Organization != null && user.Organization.OrgName != Session.OrgName)
            Session.RenameOrg(user.Organization.OrgName);
    }

    public static void Role(params int[] roles)
    {
        VerifyLiveSession();
        if (!roles.Contains(Session.RoleID))
            throw new UnauthorizedAccessException($"Access denied: the {Session.RoleName} role cannot perform this action.");
    }

    public static void Require(Permission permission)
    {
        VerifyLiveSession();
        if (!Rbac.Can(Session.RoleID, permission))
            throw new UnauthorizedAccessException($"Permission denied: the {Session.RoleName} role cannot execute '{permission}'.");
    }

    public static int Org()
    {
        VerifyLiveSession();
        if (Session.OrgID is not int id) throw new UnauthorizedAccessException("This action requires an NGO account.");
        return id;
    }

    public static void SameOrg(int recordOrgId)
    {
        if (Session.OrgID != recordOrgId) throw new UnauthorizedAccessException("Access denied: record belongs to another NGO.");
    }
}

public static class Audit
{
    /// <summary>Write Audit Log - included by every state-changing use case.</summary>
    public static void Write(AppDbContext db, string action, string table, int? recordId, string details, int? orgOverride = null, int? userOverride = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            OrgID = orgOverride ?? Session.OrgID,
            UserID = userOverride ?? (Session.IsLoggedIn ? Session.UserID : null),
            Action = action, TableName = table, RecordID = recordId,
            Details = details.Length > 500 ? details[..500] : details,
            LogDate = DateTime.Now
        });
    }

    public static void WriteChange(AppDbContext db, string action, string table, int? recordId, string summary,
        string? oldValue, string? newValue, string? reason = null, int? orgOverride = null, int? userOverride = null)
    {
        var sb = new StringBuilder(summary);
        if (!string.IsNullOrWhiteSpace(oldValue) || !string.IsNullOrWhiteSpace(newValue))
            sb.Append($" | {oldValue ?? "-"} -> {newValue ?? "-"}");
        if (!string.IsNullOrWhiteSpace(reason))
            sb.Append($" | Reason: {reason.Trim()}");
        Write(db, action, table, recordId, sb.ToString(), orgOverride, userOverride);
    }

    public static void LogExport(string reportTitle, string format, string details)
    {
        if (!Session.IsLoggedIn) return;
        try
        {
            using var db = Db.Open();
            Write(db, "Export", "Reports", null, $"Exported {reportTitle} ({format}): {details}");
            db.SaveChanges();
        }
        catch { }
    }
}

public static class PasswordHasher
{
    const int Iter = 100_000;
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iter, HashAlgorithmName.SHA256, 32);
        return $"PBKDF2${Iter}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
    public static bool Verify(string password, string stored)
    {
        try
        {
            var p = stored.Split('$');
            var salt = Convert.FromBase64String(p[2]);
            var expected = Convert.FromBase64String(p[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(p[1]), HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
    public static void ValidateStrength(string pw)
    {
        if (pw.Length < 8) throw new BusinessException("Password must be at least 8 characters.");
        if (!pw.Any(char.IsLetter) || !pw.Any(char.IsDigit)) throw new BusinessException("Password must contain letters and numbers.");
    }
}

public static class RefNo
{
    /// <summary>DN-YYYY-0001 / ER-YYYY-0001, unique per NGO (BR).</summary>
    public static string Next(IEnumerable<string> existing, string prefix)
    {
        var p = $"{prefix}-{DateTime.Today.Year}-";
        var max = existing.Where(x => x.StartsWith(p))
            .Select(x => int.TryParse(x[p.Length..], out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return $"{p}{max + 1:0000}";
    }
}

public static class Fmt
{
    public static readonly System.Globalization.CultureInfo PH = new("en-PH");
    public static string Peso(decimal v) => "₱" + v.ToString("#,##0.00", PH);
    public static string CompactPeso(decimal v) =>
        Math.Abs(v) >= 1_000_000m ? "₱" + (v / 1_000_000m).ToString("0.##", PH) + "M"
        : Math.Abs(v) >= 1_000m ? "₱" + (v / 1_000m).ToString("0.#", PH) + "K"
        : "₱" + v.ToString("#,##0", PH);
    public static string CompactLabel(string valueText, decimal value)
        => valueText.StartsWith("₱") && valueText.Length > 9 ? CompactPeso(value) : valueText;
    public static string Date(DateTime d) => d.ToString("MMM dd, yyyy");
    public static string DateTime(DateTime d) => d.ToString("MMM dd, yyyy  h:mm tt");
    public static string Seal(Guid gid)
    {
        var hash = SHA256.HashData(gid.ToByteArray());
        return "NDFMS-" + Convert.ToHexString(hash)[..8];
    }
}

public static class AppPrefs
{
    sealed class DataModel
    {
        public string LastUserName { get; set; } = "";
        public bool RememberUser { get; set; } = true;
        public bool LargeFont { get; set; }
        public int TextScaleIndex { get; set; } = 1;
        public bool HighContrast { get; set; }
        public bool ReducedMotion { get; set; }
        public bool ColorblindSafe { get; set; }
        public bool ReadableFont { get; set; }
        public bool BoldFocusRings { get; set; }
    }

    static string FilePath => Path.Combine(AppConfig.DataFolder, "prefs.json");

    static DataModel Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<DataModel>(File.ReadAllText(FilePath)) ?? new DataModel();
        }
        catch { }
        return new DataModel();
    }

    static void Save(DataModel m)
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(m)); } catch { }
    }

    public static string LastUserName => Load().LastUserName;
    public static bool RememberUser => Load().RememberUser;
    public static bool LargeFont => TextScaleIndex >= 2;
    public static int TextScaleIndex
    {
        get
        {
            var m = Load();
            if (m.TextScaleIndex == 1 && m.LargeFont) return 2;
            return Math.Clamp(m.TextScaleIndex, 0, 3);
        }
    }
    public static bool HighContrast => Load().HighContrast;
    public static bool ReducedMotion => Load().ReducedMotion;
    public static bool ColorblindSafe => Load().ColorblindSafe;
    public static bool ReadableFont => Load().ReadableFont;
    public static bool BoldFocusRings => Load().BoldFocusRings;

    public static void SetLoginUser(string userName, bool remember)
    {
        var m = Load();
        m.RememberUser = remember;
        m.LastUserName = remember ? userName.Trim() : "";
        Save(m);
    }

    public static void SetLargeFont(bool large)
    {
        var m = Load();
        m.LargeFont = large;
        m.TextScaleIndex = large ? 2 : 1;
        Save(m);
    }

    public static void SaveAccessibility(int textScaleIndex, bool highContrast, bool reducedMotion,
        bool colorblindSafe, bool readableFont, bool boldFocusRings)
    {
        var m = Load();
        m.TextScaleIndex = Math.Clamp(textScaleIndex, 0, 3);
        m.LargeFont = m.TextScaleIndex >= 2;
        m.HighContrast = highContrast;
        m.ReducedMotion = reducedMotion;
        m.ColorblindSafe = colorblindSafe;
        m.ReadableFont = readableFont;
        m.BoldFocusRings = boldFocusRings;
        Save(m);
    }
}

public static class AttachmentStore
{
    static readonly string[] AllowedExt = [".pdf", ".png", ".jpg", ".jpeg"];
    public const long MaxBytes = 5 * 1024 * 1024;

    public static (string DisplayName, string StoredPath) SaveAttachment(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new BusinessException("Selected supporting document file was not found.");

        var info = new FileInfo(sourceFilePath);
        var ext = info.Extension.ToLowerInvariant();
        if (!AllowedExt.Contains(ext))
            throw new BusinessException("Unsupported file type. Only PDF, PNG, JPG, and JPEG supporting documents are allowed.");
        if (info.Length <= 0)
            throw new BusinessException("The selected supporting document file is empty.");
        if (info.Length > MaxBytes)
            throw new BusinessException("Supporting document exceeds the 5 MB file size limit.");

        var cleanName = Path.GetFileName(info.Name);
        var storedFileName = $"{Guid.NewGuid():N}_{cleanName}";
        var destPath = Path.Combine(AppConfig.AttachmentsFolder, storedFileName);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return (cleanName, storedFileName);
    }

    public static string? ResolvePath(string? storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return null;
        if (Path.IsPathRooted(storedPath) && File.Exists(storedPath)) return storedPath;
        var inStore = Path.Combine(AppConfig.AttachmentsFolder, Path.GetFileName(storedPath));
        return File.Exists(inStore) ? inStore : null;
    }

    public static void OpenAttachment(string? storedPath)
    {
        var path = ResolvePath(storedPath) ?? throw new BusinessException("Supporting document file is not present on this device.");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }
}

public static class RequestDraftStore
{
    public record LocalDraft(int? ProgramID, int? CategoryID, string AmountText, string Purpose,
        string? AttachmentName, string? AttachmentPath, DateTime SavedAt);

    static string FileForUser(int userId) => Path.Combine(AppConfig.DataFolder, $"draft_{userId}.json");

    public static LocalDraft? Load(int userId)
    {
        if (userId <= 0) return null;
        try
        {
            var path = FileForUser(userId);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<LocalDraft>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    public static void Save(int userId, LocalDraft draft)
    {
        if (userId <= 0) return;
        try { File.WriteAllText(FileForUser(userId), JsonSerializer.Serialize(draft)); } catch { }
    }

    public static void Clear(int userId)
    {
        if (userId <= 0) return;
        try
        {
            var path = FileForUser(userId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
