using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NDFMS.Data;
using NDFMS.Infrastructure;
using NDFMS.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NDFMS.Services;

// =====================================================================================
//  REGISTRATION SERVICE (Login / Register screen)
// =====================================================================================
public static class RegisterService
{
    public record OrgOption(int OrgID, string OrgName);

    public static List<OrgOption> ActiveOrganizations()
    {
        using var db = Db.Unfiltered();
        return db.Organizations.AsNoTracking()
            .Where(o => o.Status == "Active")
            .OrderBy(o => o.OrgName)
            .Select(o => new OrgOption(o.OrgID, o.OrgName))
            .ToList();
    }

    /// <summary>Registers a new NGO organization + its Level 2 Administrator (seeds Anonymous Donor & default categories).</summary>
    public static void RegisterNewNgo(string orgName, string? address, string? contactNo, string fullName, string userName, string password, string confirmPassword)
    {
        orgName = (orgName ?? "").Trim();
        fullName = (fullName ?? "").Trim();
        userName = (userName ?? "").Trim();

        if (orgName.Length < 3) throw new BusinessException("Organization name is required (at least 3 characters).");
        if (!string.IsNullOrWhiteSpace(contactNo) && !Regex.IsMatch(contactNo.Trim(), @"^[0-9+\-\s()]{7,20}$"))
            throw new BusinessException("Contact number may contain digits, spaces, +, - and parentheses only.");
        if (fullName.Length < 2) throw new BusinessException("Administrator full name is required.");
        if (userName.Length < 4 || !Regex.IsMatch(userName, @"^[A-Za-z0-9._@\-]+$"))
            throw new BusinessException("Username must be at least 4 characters (letters, numbers, . _ - @ only).");
        if (password != confirmPassword) throw new BusinessException("Passwords do not match.");
        PasswordHasher.ValidateStrength(password);

        using var db = Db.Unfiltered();
        var lowerOrg = orgName.ToLower();
        if (db.Organizations.Any(o => o.OrgName.ToLower() == lowerOrg))
            throw new BusinessException("An NGO with this name already exists.");
        var lowerUser = userName.ToLower();
        if (db.Users.Any(u => u.UserName.ToLower() == lowerUser))
            throw new BusinessException("Username is already taken.");

        var org = new Organization
        {
            OrgName = orgName,
            Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            ContactNo = string.IsNullOrWhiteSpace(contactNo) ? null : contactNo.Trim(),
            ApprovalThreshold = 0,
            Status = "Active"
        };
        db.Organizations.Add(org);
        db.SaveChanges();

        db.Donors.Add(new Donor { OrgID = org.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" });
        foreach (var c in OrgService.DefaultCategories)
            db.ExpenseCategories.Add(new ExpenseCategory { OrgID = org.OrgID, CategoryName = c, Status = "Active" });

        var admin = new User
        {
            OrgID = org.OrgID,
            RoleID = Roles.Administrator,
            FullName = fullName,
            UserName = userName,
            PasswordHash = PasswordHasher.Hash(password),
            Status = "Active"
        };
        db.Users.Add(admin);
        db.SaveChanges();

        Audit.Write(db, "Create", "Organizations", org.OrgID, $"Self-registered NGO '{orgName}' with Administrator '{userName}'", org.OrgID, admin.UserID);
        db.SaveChanges();
    }

    public static bool IsUserNameAvailable(string userName)
    {
        var key = (userName ?? "").Trim().ToLower();
        if (key.Length < 4) return false;
        using var db = Db.Unfiltered();
        return !db.Users.AsNoTracking().Any(u => u.UserName.ToLower() == key);
    }

    public static string SuggestUserName(string fullName)
    {
        var clean = Regex.Replace((fullName ?? "").Trim().ToLower(), @"[^a-z0-9\s]", " ");
        var parts = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string baseName = parts.Length >= 2 ? $"{parts[0]}.{parts[^1]}"
            : parts.Length == 1 ? parts[0]
            : "user";
        if (baseName.Length < 4) baseName = (baseName + "staff")[..Math.Max(5, baseName.Length)];
        if (baseName.Length > 20) baseName = baseName[..20];

        if (IsUserNameAvailable(baseName)) return baseName;
        for (int i = 2; i < 100; i++)
        {
            var candidate = $"{baseName}{i}";
            if (IsUserNameAvailable(candidate)) return candidate;
        }
        return $"{baseName}{DateTime.Now:mmss}";
    }

    /// <summary>Registers a staff account under an existing active NGO (starts Inactive pending Administrator approval).</summary>
    public static void RegisterStaff(int orgId, int roleId, string fullName, string userName, string password, string confirmPassword)
    {
        if (roleId is not (Roles.FinanceOfficer or Roles.ApprovingOfficer or Roles.ProgramCoordinator))
            throw new BusinessException("Self-registration for an existing NGO is limited to Finance Officer, Approving Officer, or Program Coordinator.");
        fullName = (fullName ?? "").Trim();
        userName = (userName ?? "").Trim();
        if (fullName.Length < 2) throw new BusinessException("Full name is required.");
        if (userName.Length < 4 || !Regex.IsMatch(userName, @"^[A-Za-z0-9._@\-]+$"))
            throw new BusinessException("Username must be at least 4 characters (letters, numbers, . _ - @ only).");
        if (password != confirmPassword) throw new BusinessException("Passwords do not match.");
        PasswordHasher.ValidateStrength(password);

        using var db = Db.Unfiltered();
        var org = db.Organizations.Find(orgId) ?? throw new BusinessException("Selected NGO was not found.");
        if (org.Status != "Active") throw new BusinessException("Selected NGO is not active.");
        var lowerUser = userName.ToLower();
        if (db.Users.Any(u => u.UserName.ToLower() == lowerUser))
            throw new BusinessException("Username is already taken.");

        var u = new User
        {
            OrgID = orgId,
            RoleID = roleId,
            FullName = fullName,
            UserName = userName,
            PasswordHash = PasswordHasher.Hash(password),
            Status = "Inactive"
        };
        db.Users.Add(u);
        db.SaveChanges();
        Audit.Write(db, "Create", "Users", u.UserID, $"Self-registered {Roles.Name(roleId)} '{userName}' under '{org.OrgName}' (pending Admin approval)", orgId, u.UserID);
        db.SaveChanges();
    }
}

// =====================================================================================
//  CLOUD SYNC & LOCAL BACKUP/RESTORE (UC-14, UC-15)
// =====================================================================================
public static class SyncService
{
    public record SyncOutcome(bool Success, int Pushed, int Pulled, int Conflicts, string Message);
    public record ConflictRecord(string TableName, string RecordKey, string LocalSummary, string CloudSummary, string Resolution, DateTime Timestamp);

    static readonly object _syncGate = new();
    static string ConflictFile => Path.Combine(AppConfig.DataFolder, "last_conflicts.json");
    public static string BackupFolder
    {
        get
        {
            var dir = Path.Combine(AppConfig.DataFolder, "Backups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static List<ConflictRecord> LastConflicts()
    {
        try
        {
            if (File.Exists(ConflictFile))
                return JsonSerializer.Deserialize<List<ConflictRecord>>(File.ReadAllText(ConflictFile)) ?? [];
        }
        catch { }
        return [];
    }

    static void SaveSafetySnapshot(string tag)
    {
        try
        {
            if (!File.Exists(AppConfig.LocalDbPath)) return;
            SqliteConnection.ClearAllPools();
            File.Copy(AppConfig.LocalDbPath, Path.Combine(AppConfig.SnapshotFolder, $"auto_before_{tag}.db"), overwrite: true);
        }
        catch { }
    }

    public static bool HasSafetySnapshot()
        => File.Exists(Path.Combine(AppConfig.SnapshotFolder, "auto_before_sync.db"))
        || File.Exists(Path.Combine(AppConfig.SnapshotFolder, "auto_before_restore.db"));

    public static void RollbackLastSnapshot()
    {
        Guard.Require(Permission.RestoreBackups);
        var restoreSnap = Path.Combine(AppConfig.SnapshotFolder, "auto_before_restore.db");
        var syncSnap = Path.Combine(AppConfig.SnapshotFolder, "auto_before_sync.db");
        var target = File.Exists(restoreSnap) && (!File.Exists(syncSnap) || File.GetLastWriteTimeUtc(restoreSnap) >= File.GetLastWriteTimeUtc(syncSnap))
            ? restoreSnap : syncSnap;
        if (!File.Exists(target)) throw new BusinessException("No automatic safety snapshot is available.");
        SqliteConnection.ClearAllPools();
        File.Copy(target, AppConfig.LocalDbPath, overwrite: true);
        using var db = new AppDbContext(DbMode.Local, null);
        DbSchemaUpgrader.EnsureUpToDate(db);
        Audit.Write(db, "Restore", "Database", null, $"Rolled back local database to safety snapshot ({Path.GetFileName(target)})");
        db.SaveChanges();
    }

    public static int PendingCount()
    {
        using var db = Db.Open();
        if (Session.RoleID == Roles.SuperAdmin || Session.OrgID == null)
        {
            return db.Organizations.Count(x => x.SyncStatus == "Pending")
                 + db.Users.Count(x => x.SyncStatus == "Pending")
                 + db.Donors.Count(x => x.SyncStatus == "Pending")
                 + db.Programs.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseCategories.Count(x => x.SyncStatus == "Pending")
                 + db.ProgramCoordinators.Count(x => x.SyncStatus == "Pending")
                 + db.Donations.Count(x => x.SyncStatus == "Pending")
                 + db.FundAllocations.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseRequests.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseApprovals.Count(x => x.SyncStatus == "Pending")
                 + db.Disbursements.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseLiquidations.Count(x => x.SyncStatus == "Pending")
                 + db.ThresholdHistories.Count(x => x.SyncStatus == "Pending");
        }
        int oid = Session.OrgID.Value;
        return db.Organizations.Count(x => x.OrgID == oid && x.SyncStatus == "Pending")
             + db.Users.Count(x => x.SyncStatus == "Pending")
             + db.Donors.Count(x => x.SyncStatus == "Pending")
             + db.Programs.Count(x => x.SyncStatus == "Pending")
             + db.ExpenseCategories.Count(x => x.SyncStatus == "Pending")
             + db.ProgramCoordinators.Count(x => x.SyncStatus == "Pending")
             + db.Donations.Count(x => x.SyncStatus == "Pending")
             + db.FundAllocations.Count(x => x.SyncStatus == "Pending")
             + db.ExpenseRequests.Count(x => x.SyncStatus == "Pending")
             + db.ExpenseApprovals.Count(x => x.SyncStatus == "Pending")
             + db.Disbursements.Count(x => x.SyncStatus == "Pending")
             + db.ExpenseLiquidations.Count(x => x.SyncStatus == "Pending")
             + db.ThresholdHistories.Count(x => x.SyncStatus == "Pending");
    }

    public static int PendingQueueCount()
    {
        using var db = new AppDbContext(DbMode.Local, null);
        return db.SyncQueue.AsNoTracking().Count(q => q.SyncStatus == "Pending" || q.SyncStatus == "Failed");
    }

    public static SyncOutcome SyncNow(bool allowSystemAuto = false, int? orgOverride = null, int? userOverride = null)
    {
        if (!allowSystemAuto)
            Guard.Require(Permission.RunSync);

        int? orgScope = orgOverride ?? (Session.IsLoggedIn ? Session.OrgID : null);
        int? startedBy = userOverride ?? (Session.IsLoggedIn ? Session.UserID : null);

        lock (_syncGate)
        {
            SaveSafetySnapshot("sync");
            var conflictList = new List<ConflictRecord>();

            using var local = new AppDbContext(DbMode.Local, null) { RawSave = true };
            DbSchemaUpgrader.EnsureUpToDate(local);

            int pushed = 0, pulled = 0, conflicts = 0;
            try
            {
                using var cloud = new AppDbContext(DbMode.Cloud, null) { RawSave = true };
                DbSchemaUpgrader.EnsureUpToDate(cloud);

                // Build GlobalID maps for multi-device PK/FK alignment
                var orgCloudIdByGuid = cloud.Organizations.AsNoTracking().ToDictionary(o => o.GlobalID, o => o.OrgID);
                var orgLocalIdByGuid = local.Organizations.AsNoTracking().ToDictionary(o => o.GlobalID, o => o.OrgID);
                var orgGuidByLocalId = local.Organizations.AsNoTracking().ToDictionary(o => o.OrgID, o => o.GlobalID);
                var orgGuidByCloudId = cloud.Organizations.AsNoTracking().ToDictionary(o => o.OrgID, o => o.GlobalID);

                int nextCloudOrgId = (cloud.Organizations.AsNoTracking().Select(o => (int?)o.OrgID).Max() ?? 0) + 1;
                int nextLocalOrgId = (local.Organizations.AsNoTracking().Select(o => (int?)o.OrgID).Max() ?? 0) + 1;

                // 1. Organizations
                SyncTable(local.Organizations, cloud.Organizations, x => x.GlobalID,
                    x =>
                    {
                        int cid = orgCloudIdByGuid.TryGetValue(x.GlobalID, out var existingCid) ? existingCid
                            : (!orgGuidByCloudId.ContainsKey(x.OrgID) ? x.OrgID : nextCloudOrgId++);
                        orgCloudIdByGuid[x.GlobalID] = cid;
                        orgGuidByCloudId[cid] = x.GlobalID;
                        return new Organization
                        {
                            OrgID = cid, OrgName = x.OrgName, Address = x.Address, ContactNo = x.ContactNo,
                            ApprovalThreshold = x.ApprovalThreshold, Currency = x.Currency, TimeZoneLabel = x.TimeZoneLabel,
                            FiscalYearStartMonth = x.FiscalYearStartMonth, LowBalanceWarnPct = x.LowBalanceWarnPct,
                            RequireExpenseAttachment = x.RequireExpenseAttachment, NormalSlaDays = x.NormalSlaDays,
                            Status = x.Status, GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                        };
                    },
                    c =>
                    {
                        int lid = orgLocalIdByGuid.TryGetValue(c.GlobalID, out var existingLid) ? existingLid
                            : (!orgGuidByLocalId.ContainsKey(c.OrgID) ? c.OrgID : nextLocalOrgId++);
                        orgLocalIdByGuid[c.GlobalID] = lid;
                        orgGuidByLocalId[lid] = c.GlobalID;
                        return new Organization
                        {
                            OrgID = lid, OrgName = c.OrgName, Address = c.Address, ContactNo = c.ContactNo,
                            ApprovalThreshold = c.ApprovalThreshold, Currency = c.Currency, TimeZoneLabel = c.TimeZoneLabel,
                            FiscalYearStartMonth = c.FiscalYearStartMonth, LowBalanceWarnPct = c.LowBalanceWarnPct,
                            RequireExpenseAttachment = c.RequireExpenseAttachment, NormalSlaDays = c.NormalSlaDays,
                            Status = c.Status, GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                        };
                    },
                    (src, dst) =>
                    {
                        dst.OrgName = src.OrgName; dst.Address = src.Address; dst.ContactNo = src.ContactNo;
                        dst.ApprovalThreshold = src.ApprovalThreshold; dst.Currency = src.Currency;
                        dst.TimeZoneLabel = src.TimeZoneLabel; dst.FiscalYearStartMonth = src.FiscalYearStartMonth;
                        dst.LowBalanceWarnPct = src.LowBalanceWarnPct; dst.RequireExpenseAttachment = src.RequireExpenseAttachment;
                        dst.NormalSlaDays = src.NormalSlaDays; dst.Status = src.Status;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "Organizations", x => x.OrgName, x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                int MapOrgToCloud(int lid) => orgGuidByLocalId.TryGetValue(lid, out var g) && orgCloudIdByGuid.TryGetValue(g, out var cid) ? cid : lid;
                int MapOrgToLocal(int cid) => orgGuidByCloudId.TryGetValue(cid, out var g) && orgLocalIdByGuid.TryGetValue(g, out var lid) ? lid : cid;

                // 2. Users
                SyncTableSimple(local.Users, cloud.Users, x => x.GlobalID,
                    x => new User
                    {
                        UserID = x.UserID, OrgID = x.OrgID is int oid ? MapOrgToCloud(oid) : null, RoleID = x.RoleID, FullName = x.FullName, UserName = x.UserName,
                        PasswordHash = x.PasswordHash, Status = x.Status, FailedAttempts = x.FailedAttempts, LastLogin = x.LastLogin,
                        ActivatedAt = x.ActivatedAt, InvitedByUserID = x.InvitedByUserID, RecoveryToken = x.RecoveryToken, RecoveryTokenExpiresAt = x.RecoveryTokenExpiresAt,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new User
                    {
                        UserID = c.UserID, OrgID = c.OrgID is int oid ? MapOrgToLocal(oid) : null, RoleID = c.RoleID, FullName = c.FullName, UserName = c.UserName,
                        PasswordHash = c.PasswordHash, Status = c.Status, FailedAttempts = c.FailedAttempts, LastLogin = c.LastLogin,
                        ActivatedAt = c.ActivatedAt, InvitedByUserID = c.InvitedByUserID, RecoveryToken = c.RecoveryToken, RecoveryTokenExpiresAt = c.RecoveryTokenExpiresAt,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.RoleID = src.RoleID; dst.FullName = src.FullName; dst.UserName = src.UserName;
                        dst.PasswordHash = src.PasswordHash; dst.Status = src.Status; dst.FailedAttempts = src.FailedAttempts;
                        dst.LastLogin = src.LastLogin; dst.ActivatedAt = src.ActivatedAt; dst.InvitedByUserID = src.InvitedByUserID;
                        dst.RecoveryToken = src.RecoveryToken; dst.RecoveryTokenExpiresAt = src.RecoveryTokenExpiresAt;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "Users", x => x.UserName, x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 3. Donors
                SyncTableSimple(local.Donors, cloud.Donors, x => x.GlobalID,
                    x => new Donor
                    {
                        DonorID = x.DonorID, OrgID = MapOrgToCloud(x.OrgID), DonorType = x.DonorType, DonorName = x.DonorName,
                        ContactNo = x.ContactNo, Email = x.Email, Address = x.Address, Status = x.Status,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new Donor
                    {
                        DonorID = c.DonorID, OrgID = MapOrgToLocal(c.OrgID), DonorType = c.DonorType, DonorName = c.DonorName,
                        ContactNo = c.ContactNo, Email = c.Email, Address = c.Address, Status = c.Status,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.DonorType = src.DonorType; dst.DonorName = src.DonorName; dst.ContactNo = src.ContactNo;
                        dst.Email = src.Email; dst.Address = src.Address; dst.Status = src.Status;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "Donors", x => x.DonorName, x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 4. Programs
                SyncTableSimple(local.Programs, cloud.Programs, x => x.GlobalID,
                    x => new Models.Program
                    {
                        ProgramID = x.ProgramID, OrgID = MapOrgToCloud(x.OrgID), ProgramCode = x.ProgramCode, ProgramName = x.ProgramName,
                        Description = x.Description, StartDate = x.StartDate, EndDate = x.EndDate, Status = x.Status,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new Models.Program
                    {
                        ProgramID = c.ProgramID, OrgID = MapOrgToLocal(c.OrgID), ProgramCode = c.ProgramCode, ProgramName = c.ProgramName,
                        Description = c.Description, StartDate = c.StartDate, EndDate = c.EndDate, Status = c.Status,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.ProgramCode = src.ProgramCode; dst.ProgramName = src.ProgramName; dst.Description = src.Description;
                        dst.StartDate = src.StartDate; dst.EndDate = src.EndDate; dst.Status = src.Status;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "Programs", x => x.ProgramCode, x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 5. ExpenseCategories
                SyncTableSimple(local.ExpenseCategories, cloud.ExpenseCategories, x => x.GlobalID,
                    x => new ExpenseCategory
                    {
                        CategoryID = x.CategoryID, OrgID = MapOrgToCloud(x.OrgID), CategoryName = x.CategoryName, Description = x.Description, Status = x.Status,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ExpenseCategory
                    {
                        CategoryID = c.CategoryID, OrgID = MapOrgToLocal(c.OrgID), CategoryName = c.CategoryName, Description = c.Description, Status = c.Status,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.CategoryName = src.CategoryName; dst.Description = src.Description; dst.Status = src.Status;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "ExpenseCategories", x => x.CategoryName, x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 6. ProgramCoordinators
                SyncTableSimple(local.ProgramCoordinators, cloud.ProgramCoordinators, x => x.GlobalID,
                    x => new ProgramCoordinator
                    {
                        AssignmentID = x.AssignmentID, OrgID = MapOrgToCloud(x.OrgID), ProgramID = x.ProgramID, UserID = x.UserID,
                        AssignedBy = x.AssignedBy, DateAssigned = x.DateAssigned, Status = x.Status,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ProgramCoordinator
                    {
                        AssignmentID = c.AssignmentID, OrgID = MapOrgToLocal(c.OrgID), ProgramID = c.ProgramID, UserID = c.UserID,
                        AssignedBy = c.AssignedBy, DateAssigned = c.DateAssigned, Status = c.Status,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.ProgramID = src.ProgramID; dst.UserID = src.UserID; dst.AssignedBy = src.AssignedBy;
                        dst.DateAssigned = src.DateAssigned; dst.Status = src.Status;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => false, "ProgramCoordinators", x => $"#{x.AssignmentID}", x => x.Status, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 7. Donations (Voided is terminal)
                SyncTableSimple(local.Donations, cloud.Donations, x => x.GlobalID,
                    x => new Donation
                    {
                        DonationID = x.DonationID, OrgID = MapOrgToCloud(x.OrgID), ReferenceNo = x.ReferenceNo, DonorID = x.DonorID,
                        RecordedBy = x.RecordedBy, Amount = x.Amount, DonationDate = x.DonationDate,
                        Classification = x.Classification, DesignatedProgramID = x.DesignatedProgramID,
                        Status = x.Status, VoidReason = x.VoidReason, Remarks = x.Remarks,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new Donation
                    {
                        DonationID = c.DonationID, OrgID = MapOrgToLocal(c.OrgID), ReferenceNo = c.ReferenceNo, DonorID = c.DonorID,
                        RecordedBy = c.RecordedBy, Amount = c.Amount, DonationDate = c.DonationDate,
                        Classification = c.Classification, DesignatedProgramID = c.DesignatedProgramID,
                        Status = c.Status, VoidReason = c.VoidReason, Remarks = c.Remarks,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.ReferenceNo = src.ReferenceNo; dst.DonorID = src.DonorID; dst.Amount = src.Amount;
                        dst.DonationDate = src.DonationDate; dst.Classification = src.Classification;
                        dst.DesignatedProgramID = src.DesignatedProgramID; dst.Status = src.Status;
                        dst.VoidReason = src.VoidReason; dst.Remarks = src.Remarks;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    d => d.Status == "Voided", "Donations", x => x.ReferenceNo, x => $"{x.Status} ({Fmt.Peso(x.Amount)})", conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 8. FundAllocations (Reversed is terminal)
                SyncTableSimple(local.FundAllocations, cloud.FundAllocations, x => x.GlobalID,
                    x => new FundAllocation
                    {
                        AllocationID = x.AllocationID, OrgID = MapOrgToCloud(x.OrgID), DonationID = x.DonationID, ProgramID = x.ProgramID,
                        AllocatedBy = x.AllocatedBy, AllocatedAmount = x.AllocatedAmount, AllocationDate = x.AllocationDate,
                        AllocationType = x.AllocationType, Status = x.Status, ReverseReason = x.ReverseReason,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new FundAllocation
                    {
                        AllocationID = c.AllocationID, OrgID = MapOrgToLocal(c.OrgID), DonationID = c.DonationID, ProgramID = c.ProgramID,
                        AllocatedBy = c.AllocatedBy, AllocatedAmount = c.AllocatedAmount, AllocationDate = c.AllocationDate,
                        AllocationType = c.AllocationType, Status = c.Status, ReverseReason = c.ReverseReason,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.AllocatedAmount = src.AllocatedAmount; dst.AllocationDate = src.AllocationDate;
                        dst.AllocationType = src.AllocationType; dst.Status = src.Status; dst.ReverseReason = src.ReverseReason;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    a => a.Status == "Reversed", "FundAllocations", x => $"#{x.AllocationID}", x => $"{x.Status} ({Fmt.Peso(x.AllocatedAmount)})", conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 9. ExpenseRequests (Disbursed is terminal)
                SyncTableSimple(local.ExpenseRequests, cloud.ExpenseRequests, x => x.GlobalID,
                    x => new ExpenseRequest
                    {
                        RequestID = x.RequestID, OrgID = MapOrgToCloud(x.OrgID), RequestNo = x.RequestNo, ProgramID = x.ProgramID,
                        CategoryID = x.CategoryID, RequestedBy = x.RequestedBy, Amount = x.Amount, Purpose = x.Purpose,
                        DateRequested = x.DateRequested, RequiredApprovals = x.RequiredApprovals, Status = x.Status,
                        AttachmentName = x.AttachmentName, AttachmentPath = x.AttachmentPath, RevisionNotes = x.RevisionNotes,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ExpenseRequest
                    {
                        RequestID = c.RequestID, OrgID = MapOrgToLocal(c.OrgID), RequestNo = c.RequestNo, ProgramID = c.ProgramID,
                        CategoryID = c.CategoryID, RequestedBy = c.RequestedBy, Amount = c.Amount, Purpose = c.Purpose,
                        DateRequested = c.DateRequested, RequiredApprovals = c.RequiredApprovals, Status = c.Status,
                        AttachmentName = c.AttachmentName, AttachmentPath = c.AttachmentPath, RevisionNotes = c.RevisionNotes,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.ProgramID = src.ProgramID; dst.CategoryID = src.CategoryID; dst.Amount = src.Amount;
                        dst.Purpose = src.Purpose; dst.RequiredApprovals = src.RequiredApprovals; dst.Status = src.Status;
                        dst.AttachmentName = src.AttachmentName; dst.AttachmentPath = src.AttachmentPath; dst.RevisionNotes = src.RevisionNotes;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    r => r.Status == "Disbursed", "ExpenseRequests", x => x.RequestNo, x => $"{x.Status} ({Fmt.Peso(x.Amount)})", conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 10. ExpenseApprovals
                SyncTableSimple(local.ExpenseApprovals, cloud.ExpenseApprovals, x => x.GlobalID,
                    x => new ExpenseApproval
                    {
                        ApprovalID = x.ApprovalID, OrgID = MapOrgToCloud(x.OrgID), RequestID = x.RequestID, ApproverID = x.ApproverID,
                        StepNo = x.StepNo, Decision = x.Decision, DecisionDate = x.DecisionDate, Remarks = x.Remarks,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ExpenseApproval
                    {
                        ApprovalID = c.ApprovalID, OrgID = MapOrgToLocal(c.OrgID), RequestID = c.RequestID, ApproverID = c.ApproverID,
                        StepNo = c.StepNo, Decision = c.Decision, DecisionDate = c.DecisionDate, Remarks = c.Remarks,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.Decision = src.Decision; dst.DecisionDate = src.DecisionDate; dst.Remarks = src.Remarks;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => true, "ExpenseApprovals", x => $"#{x.ApprovalID}", x => x.Decision, conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 11. Disbursements
                SyncTableSimple(local.Disbursements, cloud.Disbursements, x => x.GlobalID,
                    x => new Disbursement
                    {
                        DisbursementID = x.DisbursementID, OrgID = MapOrgToCloud(x.OrgID), RequestID = x.RequestID, ReleasedBy = x.ReleasedBy,
                        Amount = x.Amount, DisbursementDate = x.DisbursementDate, VoucherNo = x.VoucherNo,
                        PaymentMethod = x.PaymentMethod, PaymentReference = x.PaymentReference, PayeeName = x.PayeeName, IsPartial = x.IsPartial,
                        Remarks = x.Remarks, GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new Disbursement
                    {
                        DisbursementID = c.DisbursementID, OrgID = MapOrgToLocal(c.OrgID), RequestID = c.RequestID, ReleasedBy = c.ReleasedBy,
                        Amount = c.Amount, DisbursementDate = c.DisbursementDate, VoucherNo = c.VoucherNo,
                        PaymentMethod = c.PaymentMethod, PaymentReference = c.PaymentReference, PayeeName = c.PayeeName, IsPartial = c.IsPartial,
                        Remarks = c.Remarks, GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.VoucherNo = src.VoucherNo; dst.PaymentMethod = src.PaymentMethod; dst.PaymentReference = src.PaymentReference;
                        dst.PayeeName = src.PayeeName; dst.IsPartial = src.IsPartial; dst.Remarks = src.Remarks;
                        dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    _ => true, "Disbursements", x => x.VoucherNo, x => Fmt.Peso(x.Amount), conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 12. ExpenseLiquidations (Verified is terminal)
                SyncTableSimple(local.ExpenseLiquidations, cloud.ExpenseLiquidations, x => x.GlobalID,
                    x => new ExpenseLiquidation
                    {
                        LiquidationID = x.LiquidationID, OrgID = MapOrgToCloud(x.OrgID), RequestID = x.RequestID,
                        SubmittedBy = x.SubmittedBy, ReviewedBy = x.ReviewedBy, LiquidationNo = x.LiquidationNo,
                        DisbursedAmount = x.DisbursedAmount, ActualSpent = x.ActualSpent, UnusedAmount = x.UnusedAmount,
                        ReturnMethod = x.ReturnMethod, ExpenseBreakdown = x.ExpenseBreakdown, SettlementNotes = x.SettlementNotes,
                        ReceiptName = x.ReceiptName, ReceiptPath = x.ReceiptPath, Status = x.Status,
                        DateSubmitted = x.DateSubmitted, ReviewedDate = x.ReviewedDate, ReviewerRemarks = x.ReviewerRemarks,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ExpenseLiquidation
                    {
                        LiquidationID = c.LiquidationID, OrgID = MapOrgToLocal(c.OrgID), RequestID = c.RequestID,
                        SubmittedBy = c.SubmittedBy, ReviewedBy = c.ReviewedBy, LiquidationNo = c.LiquidationNo,
                        DisbursedAmount = c.DisbursedAmount, ActualSpent = c.ActualSpent, UnusedAmount = c.UnusedAmount,
                        ReturnMethod = c.ReturnMethod, ExpenseBreakdown = c.ExpenseBreakdown, SettlementNotes = c.SettlementNotes,
                        ReceiptName = c.ReceiptName, ReceiptPath = c.ReceiptPath, Status = c.Status,
                        DateSubmitted = c.DateSubmitted, ReviewedDate = c.ReviewedDate, ReviewerRemarks = c.ReviewerRemarks,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) =>
                    {
                        dst.ReviewedBy = src.ReviewedBy; dst.DisbursedAmount = src.DisbursedAmount;
                        dst.ActualSpent = src.ActualSpent; dst.UnusedAmount = src.UnusedAmount;
                        dst.ReturnMethod = src.ReturnMethod; dst.ExpenseBreakdown = src.ExpenseBreakdown;
                        dst.SettlementNotes = src.SettlementNotes; dst.ReceiptName = src.ReceiptName;
                        dst.ReceiptPath = src.ReceiptPath; dst.Status = src.Status;
                        dst.DateSubmitted = src.DateSubmitted; dst.ReviewedDate = src.ReviewedDate;
                        dst.ReviewerRemarks = src.ReviewerRemarks; dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced";
                    },
                    l => l.Status == "Verified", "ExpenseLiquidations", x => x.LiquidationNo, x => $"{x.Status} ({Fmt.Peso(x.ActualSpent)})", conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // 13. ThresholdHistories (append-only)
                SyncTableSimple(local.ThresholdHistories, cloud.ThresholdHistories, x => x.GlobalID,
                    x => new ThresholdHistory
                    {
                        HistoryID = x.HistoryID, OrgID = MapOrgToCloud(x.OrgID), ChangedBy = x.ChangedBy,
                        OldThreshold = x.OldThreshold, NewThreshold = x.NewThreshold, Reason = x.Reason, ChangedAt = x.ChangedAt,
                        GlobalID = x.GlobalID, CreatedAt = x.CreatedAt, UpdatedAt = x.UpdatedAt, SyncStatus = "Synced"
                    },
                    c => new ThresholdHistory
                    {
                        HistoryID = c.HistoryID, OrgID = MapOrgToLocal(c.OrgID), ChangedBy = c.ChangedBy,
                        OldThreshold = c.OldThreshold, NewThreshold = c.NewThreshold, Reason = c.Reason, ChangedAt = c.ChangedAt,
                        GlobalID = c.GlobalID, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt, SyncStatus = "Synced"
                    },
                    (src, dst) => { dst.Reason = src.Reason; dst.UpdatedAt = src.UpdatedAt; dst.SyncStatus = "Synced"; },
                    _ => true, "ThresholdHistories", x => $"#{x.HistoryID}", x => Fmt.Peso(x.NewThreshold), conflictList, ref pushed, ref pulled, ref conflicts);
                cloud.SaveChanges();
                local.SaveChanges();

                // Reconcile SyncQueue & record Cloud ProcessedSyncOps (idempotent operation log)
                var pendingQueue = local.SyncQueue.Where(q => q.SyncStatus == "Pending" || q.SyncStatus == "Failed").ToList();
                var processedGuids = cloud.ProcessedSyncOps.AsNoTracking().Select(p => p.OperationGuid).ToHashSet();
                int nextCloudOpId = (cloud.ProcessedSyncOps.AsNoTracking().Select(p => (int?)p.OpID).Max() ?? 0) + 1;
                foreach (var q in pendingQueue)
                {
                    if (!processedGuids.Contains(q.OperationGuid))
                    {
                        cloud.ProcessedSyncOps.Add(new ProcessedSyncOp
                        {
                            OpID = nextCloudOpId++,
                            OperationGuid = q.OperationGuid,
                            TableName = q.EntityType,
                            RecordKey = q.EntityKey,
                            ProcessedAt = DateTime.Now
                        });
                        processedGuids.Add(q.OperationGuid);
                    }
                    q.SyncStatus = "Synced";
                    q.LastAttemptAt = DateTime.Now;
                    q.LastError = null;
                }
                if (pushed > 0 && pendingQueue.Count == 0)
                {
                    cloud.ProcessedSyncOps.Add(new ProcessedSyncOp
                    {
                        OpID = nextCloudOpId++,
                        OperationGuid = Guid.NewGuid(),
                        TableName = "BatchSync",
                        RecordKey = orgScope?.ToString() ?? "Platform",
                        ProcessedAt = DateTime.Now
                    });
                }
                cloud.SaveChanges();
                local.SaveChanges();

                // 14. AuditLogs (append-only bi-directional sync with conflict-free ID assignment)
                var cloudLogs = cloud.AuditLogs.AsNoTracking().ToList();
                var localLogs = local.AuditLogs.AsNoTracking().ToList();
                var cloudLogIds = cloudLogs.Select(a => a.LogID).ToHashSet();
                var localLogIds = localLogs.Select(a => a.LogID).ToHashSet();
                var cloudLogSigs = cloudLogs.Select(a => $"{a.LogDate:s}|{a.UserID}|{a.Action}|{a.TableName}|{a.RecordID}|{a.Details}").ToHashSet();
                var localLogSigs = localLogs.Select(a => $"{a.LogDate:s}|{a.UserID}|{a.Action}|{a.TableName}|{a.RecordID}|{a.Details}").ToHashSet();
                int nextCloudLogId = (cloudLogIds.Count > 0 ? cloudLogIds.Max() : 0) + 1;
                foreach (var a in localLogs)
                {
                    var sig = $"{a.LogDate:s}|{a.UserID}|{a.Action}|{a.TableName}|{a.RecordID}|{a.Details}";
                    if (cloudLogSigs.Contains(sig)) continue;
                    int targetId = !cloudLogIds.Contains(a.LogID) ? a.LogID : nextCloudLogId++;
                    cloudLogIds.Add(targetId);
                    cloudLogSigs.Add(sig);
                    cloud.AuditLogs.Add(new AuditLog
                    {
                        LogID = targetId, OrgID = a.OrgID is int auditOrgId ? MapOrgToCloud(auditOrgId) : null, UserID = a.UserID, Action = a.Action,
                        TableName = a.TableName, RecordID = a.RecordID, Details = a.Details, LogDate = a.LogDate
                    });
                    pushed++;
                }
                foreach (var c in cloudLogs)
                {
                    var sig = $"{c.LogDate:s}|{c.UserID}|{c.Action}|{c.TableName}|{c.RecordID}|{c.Details}";
                    if (localLogSigs.Contains(sig)) continue;
                    localLogSigs.Add(sig);
                    var mappedOrg = c.OrgID is int coid ? MapOrgToLocal(coid) : (int?)null;
                    local.AuditLogs.Add(new AuditLog
                    {
                        OrgID = mappedOrg, UserID = c.UserID, Action = c.Action,
                        TableName = c.TableName, RecordID = c.RecordID, Details = c.Details, LogDate = c.LogDate
                    });
                    pulled++;
                }
                cloud.SaveChanges();
                local.SaveChanges();

                try
                {
                    File.WriteAllText(ConflictFile, JsonSerializer.Serialize(conflictList));
                }
                catch { }

                var result = conflicts > 0 ? "Conflict" : "Success";
                var msg = $"Synchronization completed. Pushed {pushed}, pulled {pulled}, conflicts resolved {conflicts}.";
                var log = new SyncLog
                {
                    OrgID = orgScope, StartedBy = startedBy, SyncDate = DateTime.Now,
                    RecordsPushed = pushed, RecordsPulled = pulled, Result = result, Message = msg
                };
                local.SyncLogs.Add(log);
                local.SaveChanges();

                int targetSyncId = cloud.SyncLogs.AsNoTracking().Any(s => s.SyncID == log.SyncID)
                    ? (cloud.SyncLogs.AsNoTracking().Select(s => (int?)s.SyncID).Max() ?? 0) + 1
                    : log.SyncID;
                cloud.SyncLogs.Add(new SyncLog
                {
                    SyncID = targetSyncId,
                    OrgID = log.OrgID is int oid ? MapOrgToCloud(oid) : null, StartedBy = log.StartedBy, SyncDate = log.SyncDate,
                    RecordsPushed = log.RecordsPushed, RecordsPulled = log.RecordsPulled, Result = log.Result, Message = log.Message
                });
                cloud.SaveChanges();

                if (startedBy != null)
                {
                    var syncAudit = new AuditLog
                    {
                        OrgID = orgScope,
                        UserID = startedBy,
                        Action = "Sync",
                        TableName = "SyncLogs",
                        RecordID = log.SyncID,
                        Details = msg.Length > 500 ? msg[..500] : msg,
                        LogDate = DateTime.Now
                    };
                    local.AuditLogs.Add(syncAudit);
                    local.SaveChanges();

                    int targetAuditId = !cloud.AuditLogs.AsNoTracking().Any(a => a.LogID == syncAudit.LogID)
                        ? syncAudit.LogID
                        : (cloud.AuditLogs.AsNoTracking().Select(a => (int?)a.LogID).Max() ?? 0) + 1;
                    cloud.AuditLogs.Add(new AuditLog
                    {
                        LogID = targetAuditId,
                        OrgID = syncAudit.OrgID is int aoid ? MapOrgToCloud(aoid) : null,
                        UserID = syncAudit.UserID,
                        Action = syncAudit.Action,
                        TableName = syncAudit.TableName,
                        RecordID = log.SyncID,
                        Details = syncAudit.Details,
                        LogDate = syncAudit.LogDate
                    });
                    cloud.SaveChanges();
                }

                ConnectivityService.MarkSynced(pendingNow: 0);
                return new SyncOutcome(true, pushed, pulled, conflicts, msg);
            }
            catch (Exception ex)
            {
                AppLogger.Error("SyncService", ex, ErrorCategory.Synchronization, "Cloud Sync");
                var safeErr = ErrorHandler.ToUserMessage(ex, "Cloud Sync");
                ConnectivityService.MarkError(safeErr);
                int[] backoffSecs = [5, 15, 30, 60, 300];
                foreach (var q in local.SyncQueue.Where(x => x.SyncStatus == "Pending" || x.SyncStatus == "Failed").ToList())
                {
                    q.RetryCount++;
                    int idx = Math.Min(q.RetryCount - 1, backoffSecs.Length - 1);
                    q.NextRetryAt = DateTime.Now.AddSeconds(backoffSecs[Math.Max(0, idx)]);
                    q.LastAttemptAt = DateTime.Now;
                    q.SyncStatus = "Failed";
                    q.LastError = safeErr.Length > 500 ? safeErr[..500] : safeErr;
                }
                var failLog = new SyncLog
                {
                    OrgID = orgScope, StartedBy = startedBy, SyncDate = DateTime.Now,
                    RecordsPushed = pushed, RecordsPulled = pulled, Result = "Failed",
                    Message = safeErr.Length > 950 ? safeErr[..950] : safeErr
                };
                local.SyncLogs.Add(failLog);
                if (startedBy != null)
                    Audit.Write(local, "Sync", "SyncLogs", null, $"Sync failed: {failLog.Message}", orgScope, startedBy);
                local.SaveChanges();
                return new SyncOutcome(false, pushed, pulled, conflicts, safeErr);
            }
        }
    }

    static void SyncTable<T>(
        DbSet<T> localSet, DbSet<T> cloudSet, Func<T, Guid> keyFn,
        Func<T, T> cloneForCloud, Func<T, T> cloneForLocal, Action<T, T> copyInto, Func<T, bool> isTerminal,
        string tableName, Func<T, string> labelFn, Func<T, string> stateFn, List<ConflictRecord> conflictList,
        ref int pushed, ref int pulled, ref int conflicts) where T : SyncEntity
        => SyncTableSimple(localSet, cloudSet, keyFn, cloneForCloud, cloneForLocal, copyInto, isTerminal, tableName, labelFn, stateFn, conflictList, ref pushed, ref pulled, ref conflicts);

    static void SyncTableSimple<T>(
        DbSet<T> localSet, DbSet<T> cloudSet, Func<T, Guid> keyFn,
        Func<T, T> cloneForCloud, Func<T, T> cloneForLocal, Action<T, T> copyInto, Func<T, bool> isTerminal,
        string tableName, Func<T, string> labelFn, Func<T, string> stateFn, List<ConflictRecord> conflictList,
        ref int pushed, ref int pulled, ref int conflicts) where T : SyncEntity
    {
        var localRows = localSet.ToList();
        var cloudRows = cloudSet.ToList();
        var cloudByGuid = cloudRows.ToDictionary(keyFn);
        var localByGuid = localRows.ToDictionary(keyFn);

        foreach (var l in localRows)
        {
            var gid = keyFn(l);
            if (!cloudByGuid.TryGetValue(gid, out var c))
            {
                cloudSet.Add(cloneForCloud(l));
                l.SyncStatus = "Synced";
                pushed++;
            }
            else if (l.SyncStatus == "Pending")
            {
                if (isTerminal(c) && !isTerminal(l))
                {
                    conflictList.Add(new ConflictRecord(tableName, labelFn(l), stateFn(l), stateFn(c), "Cloud kept (terminal status)", DateTime.Now));
                    copyInto(c, l);
                    l.SyncStatus = "Synced";
                    pulled++;
                    conflicts++;
                }
                else if (c.UpdatedAt > l.UpdatedAt && !isTerminal(l))
                {
                    conflictList.Add(new ConflictRecord(tableName, labelFn(l), $"{stateFn(l)} ({l.UpdatedAt:g})", $"{stateFn(c)} ({c.UpdatedAt:g})", "Cloud kept (newer timestamp)", DateTime.Now));
                    copyInto(c, l);
                    l.SyncStatus = "Synced";
                    pulled++;
                    conflicts++;
                }
                else
                {
                    copyInto(l, c);
                    l.SyncStatus = "Synced";
                    pushed++;
                }
            }
            else if (c.UpdatedAt > l.UpdatedAt || (isTerminal(c) && !isTerminal(l)))
            {
                copyInto(c, l);
                l.SyncStatus = "Synced";
                pulled++;
            }
        }

        foreach (var c in cloudRows)
        {
            var gid = keyFn(c);
            if (!localByGuid.ContainsKey(gid))
            {
                var copy = cloneForLocal(c);
                copy.SyncStatus = "Synced";
                localSet.Add(copy);
                pulled++;
            }
        }
    }

    public record CloudParityRow(string TableName, int LocalCount, int CloudCount, string Status);
    public record DeepParityRow(string Area, int LocalCount, int CloudCount, int MissingOnCloud, int ExtraOnCloud,
        decimal LocalTotal, decimal CloudTotal, int OrphanCount, string Status);
    public record RestorePreviewInfo(bool Valid, string FileName, string FileSizeText, string CreatedText, string Sha256,
        int Organizations, int Users, int Donations, int Requests, int Liquidations, int PendingLocalSyncCount, string VerificationSummary);
    public record BackupHistoryRow(int BackupID, string FileName, string SizeText, string ChecksumShort, int SchemaVersion, string CreatedByName, DateTime CreatedAt, string Notes);

    public static List<CloudParityRow> CompareLocalAndCloudParity()
    {
        Guard.Require(Permission.RunSync);
        using var local = new AppDbContext(DbMode.Local, null);
        using var cloud = new AppDbContext(DbMode.Cloud, null);
        DbSchemaUpgrader.EnsureUpToDate(local);
        DbSchemaUpgrader.EnsureUpToDate(cloud);

        static CloudParityRow Row(string name, int loc, int cld)
            => new(name, loc, cld, loc == cld ? "Matched" : (loc > cld ? $"Local +{loc - cld}" : $"Cloud +{cld - loc}"));

        return
        [
            Row("Organizations", local.Organizations.AsNoTracking().Count(), cloud.Organizations.AsNoTracking().Count()),
            Row("Users", local.Users.AsNoTracking().Count(), cloud.Users.AsNoTracking().Count()),
            Row("Donors", local.Donors.AsNoTracking().Count(), cloud.Donors.AsNoTracking().Count()),
            Row("Programs", local.Programs.AsNoTracking().Count(), cloud.Programs.AsNoTracking().Count()),
            Row("ExpenseCategories", local.ExpenseCategories.AsNoTracking().Count(), cloud.ExpenseCategories.AsNoTracking().Count()),
            Row("ProgramCoordinators", local.ProgramCoordinators.AsNoTracking().Count(), cloud.ProgramCoordinators.AsNoTracking().Count()),
            Row("Donations", local.Donations.AsNoTracking().Count(), cloud.Donations.AsNoTracking().Count()),
            Row("FundAllocations", local.FundAllocations.AsNoTracking().Count(), cloud.FundAllocations.AsNoTracking().Count()),
            Row("ExpenseRequests", local.ExpenseRequests.AsNoTracking().Count(), cloud.ExpenseRequests.AsNoTracking().Count()),
            Row("ExpenseApprovals", local.ExpenseApprovals.AsNoTracking().Count(), cloud.ExpenseApprovals.AsNoTracking().Count()),
            Row("Disbursements", local.Disbursements.AsNoTracking().Count(), cloud.Disbursements.AsNoTracking().Count()),
            Row("ExpenseLiquidations", local.ExpenseLiquidations.AsNoTracking().Count(), cloud.ExpenseLiquidations.AsNoTracking().Count()),
            Row("ThresholdHistories", local.ThresholdHistories.AsNoTracking().Count(), cloud.ThresholdHistories.AsNoTracking().Count()),
            Row("AuditLogs", local.AuditLogs.AsNoTracking().Count(), cloud.AuditLogs.AsNoTracking().Count())
        ];
    }

    public static List<DeepParityRow> CompareLocalAndCloudDeepParity()
    {
        Guard.Require(Permission.RunSync);
        using var local = new AppDbContext(DbMode.Local, null);
        using var cloud = new AppDbContext(DbMode.Cloud, null);
        DbSchemaUpgrader.EnsureUpToDate(local);
        DbSchemaUpgrader.EnsureUpToDate(cloud);

        static DeepParityRow CheckGuids<T>(string area, IReadOnlyList<T> loc, IReadOnlyList<T> cld, Func<T, Guid> guidFn,
            Func<T, decimal>? totalFn = null, int orphanCount = 0)
        {
            var lGuids = loc.Select(guidFn).ToHashSet();
            var cGuids = cld.Select(guidFn).ToHashSet();
            int missing = lGuids.Count(g => !cGuids.Contains(g));
            int extra = cGuids.Count(g => !lGuids.Contains(g));
            decimal lTotal = totalFn != null ? decimal.Round(loc.Sum(totalFn), 2) : 0m;
            decimal cTotal = totalFn != null ? decimal.Round(cld.Sum(totalFn), 2) : 0m;
            bool ok = loc.Count == cld.Count && missing == 0 && extra == 0 && lTotal == cTotal && orphanCount == 0;
            string status = ok ? "Verified Matched"
                : orphanCount > 0 ? $"Orphan FK ({orphanCount})"
                : missing > 0 || extra > 0 ? $"GUID Drift (-{missing}/+{extra})"
                : lTotal != cTotal ? $"Total Diff ({Fmt.Peso(lTotal - cTotal)})"
                : $"Count Diff ({loc.Count} vs {cld.Count})";
            return new DeepParityRow(area, loc.Count, cld.Count, missing, extra, lTotal, cTotal, orphanCount, status);
        }

        var lOrgs = local.Organizations.AsNoTracking().ToList();
        var cOrgs = cloud.Organizations.AsNoTracking().ToList();
        var lUsers = local.Users.AsNoTracking().ToList();
        var cUsers = cloud.Users.AsNoTracking().ToList();
        var lDonors = local.Donors.AsNoTracking().ToList();
        var cDonors = cloud.Donors.AsNoTracking().ToList();
        var lProgs = local.Programs.AsNoTracking().ToList();
        var cProgs = cloud.Programs.AsNoTracking().ToList();
        var lCats = local.ExpenseCategories.AsNoTracking().ToList();
        var cCats = cloud.ExpenseCategories.AsNoTracking().ToList();
        var lPcs = local.ProgramCoordinators.AsNoTracking().ToList();
        var cPcs = cloud.ProgramCoordinators.AsNoTracking().ToList();
        var lDons = local.Donations.AsNoTracking().ToList();
        var cDons = cloud.Donations.AsNoTracking().ToList();
        var lAllocs = local.FundAllocations.AsNoTracking().ToList();
        var cAllocs = cloud.FundAllocations.AsNoTracking().ToList();
        var lReqs = local.ExpenseRequests.AsNoTracking().ToList();
        var cReqs = cloud.ExpenseRequests.AsNoTracking().ToList();
        var lApps = local.ExpenseApprovals.AsNoTracking().ToList();
        var cApps = cloud.ExpenseApprovals.AsNoTracking().ToList();
        var lDisbs = local.Disbursements.AsNoTracking().ToList();
        var cDisbs = cloud.Disbursements.AsNoTracking().ToList();
        var lLiqs = local.ExpenseLiquidations.AsNoTracking().ToList();
        var cLiqs = cloud.ExpenseLiquidations.AsNoTracking().ToList();
        var lThresh = local.ThresholdHistories.AsNoTracking().ToList();
        var cThresh = cloud.ThresholdHistories.AsNoTracking().ToList();

        var lDonIds = lDons.Select(x => x.DonationID).ToHashSet();
        var lProgIds = lProgs.Select(x => x.ProgramID).ToHashSet();
        var lReqIds = lReqs.Select(x => x.RequestID).ToHashSet();
        var cDonIds = cDons.Select(x => x.DonationID).ToHashSet();
        var cProgIds = cProgs.Select(x => x.ProgramID).ToHashSet();
        var cReqIds = cReqs.Select(x => x.RequestID).ToHashSet();

        int allocOrphans = lAllocs.Count(a => !lDonIds.Contains(a.DonationID) || !lProgIds.Contains(a.ProgramID))
                         + cAllocs.Count(a => !cDonIds.Contains(a.DonationID) || !cProgIds.Contains(a.ProgramID));
        int reqOrphans = lReqs.Count(r => !lProgIds.Contains(r.ProgramID))
                       + cReqs.Count(r => !cProgIds.Contains(r.ProgramID));
        int disbOrphans = lDisbs.Count(d => !lReqIds.Contains(d.RequestID))
                        + cDisbs.Count(d => !cReqIds.Contains(d.RequestID));
        int liqOrphans = lLiqs.Count(l => !lReqIds.Contains(l.RequestID))
                       + cLiqs.Count(l => !cReqIds.Contains(l.RequestID));

        return
        [
            CheckGuids("Organizations", lOrgs, cOrgs, x => x.GlobalID),
            CheckGuids("Users", lUsers, cUsers, x => x.GlobalID),
            CheckGuids("Donors", lDonors, cDonors, x => x.GlobalID),
            CheckGuids("Programs", lProgs, cProgs, x => x.GlobalID),
            CheckGuids("ExpenseCategories", lCats, cCats, x => x.GlobalID),
            CheckGuids("ProgramCoordinators", lPcs, cPcs, x => x.GlobalID),
            CheckGuids("Donations (Recorded Total)", lDons, cDons, x => x.GlobalID, x => x.Status == "Recorded" ? x.Amount : 0m),
            CheckGuids("FundAllocations (Active Total)", lAllocs, cAllocs, x => x.GlobalID, x => x.Status == "Active" ? x.AllocatedAmount : 0m, allocOrphans),
            CheckGuids("ExpenseRequests (Approved/Paid)", lReqs, cReqs, x => x.GlobalID, x => x.Status is "Approved" or "Partially Disbursed" or "Disbursed" ? x.Amount : 0m, reqOrphans),
            CheckGuids("ExpenseApprovals", lApps, cApps, x => x.GlobalID),
            CheckGuids("Disbursements (Cash Total)", lDisbs, cDisbs, x => x.GlobalID, x => x.Amount, disbOrphans),
            CheckGuids("ExpenseLiquidations (Spent Total)", lLiqs, cLiqs, x => x.GlobalID, x => x.Status == "Verified" ? x.ActualSpent : 0m, liqOrphans),
            CheckGuids("ThresholdHistories", lThresh, cThresh, x => x.GlobalID)
        ];
    }

    public static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    public static List<BackupHistoryRow> ListBackupHistory()
    {
        Guard.Require(Permission.ManageBackups);
        using var db = new AppDbContext(DbMode.Local, null);
        return db.BackupHistory.AsNoTracking()
            .OrderByDescending(b => b.CreatedAt).Take(50).ToList()
            .Select(b => new BackupHistoryRow(
                b.BackupID, b.FileName,
                b.FileSizeBytes >= 1048576 ? $"{b.FileSizeBytes / 1048576.0:0.##} MB" : $"{Math.Max(1, b.FileSizeBytes / 1024.0):0.#} KB",
                b.Sha256Checksum.Length > 12 ? b.Sha256Checksum[..12] + "..." : b.Sha256Checksum,
                b.SchemaVersion,
                string.IsNullOrWhiteSpace(b.CreatedByUser) ? "System" : b.CreatedByUser,
                b.CreatedAt, b.VerificationResult))
            .ToList();
    }

    public static (bool Valid, string Summary) VerifyBackupFile(string filePath)
    {
        Guard.Require(Permission.ManageBackups);
        if (!File.Exists(filePath)) return (false, "Backup file was not found on disk.");
        try
        {
            var sha = ComputeSha256(filePath);
            using var conn = new SqliteConnection($"Data Source={filePath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var integrity = cmd.ExecuteScalar()?.ToString() ?? "";
            if (!integrity.Equals("ok", StringComparison.OrdinalIgnoreCase))
                return (false, $"Backup integrity check failed: {integrity}");

            cmd.CommandText = "PRAGMA foreign_key_check;";
            using (var rdr = cmd.ExecuteReader())
            {
                if (rdr.Read())
                    return (false, $"Backup foreign key check failed on table '{rdr.GetValue(0)}'.");
            }

            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('Organizations','Users','Donors','Programs','ExpenseCategories','ProgramCoordinators','Donations','FundAllocations','ExpenseRequests','Disbursements');";
            int tableCount = Convert.ToInt32(cmd.ExecuteScalar());
            if (tableCount < 10)
                return (false, $"Backup is missing required NDFMS tables ({tableCount}/10 found).");

            BackupHistoryRecord? recorded = null;
            try
            {
                using var localDb = new AppDbContext(DbMode.Local, null);
                recorded = localDb.BackupHistory.AsNoTracking()
                    .FirstOrDefault(b => b.FileName == Path.GetFileName(filePath));
            }
            catch { }
            if (recorded != null && !string.Equals(recorded.Sha256Checksum, sha, StringComparison.OrdinalIgnoreCase))
                return (false, $"SHA-256 checksum mismatch! Expected {recorded.Sha256Checksum[..12]}, computed {sha[..12]}. File may be tampered or corrupted.");

            int CountOf(string table)
            {
                cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
            var summary = $"Verified NDFMS backup (OK, FK clean, SHA-256: {sha[..12]}...) — {CountOf("Organizations")} NGO(s), {CountOf("Users")} user(s), {CountOf("Donations")} donation(s), {CountOf("ExpenseRequests")} request(s).";
            return (true, summary);
        }
        catch (Exception ex)
        {
            return (false, ErrorHandler.ToUserMessage(ex, "Backup Verification"));
        }
    }

    public static RestorePreviewInfo GetRestorePreview(string sourcePath)
    {
        Guard.Require(Permission.RestoreBackups);
        var (ok, summary) = VerifyBackupFile(sourcePath);
        var fi = new FileInfo(sourcePath);
        string sizeText = fi.Exists ? (fi.Length >= 1048576 ? $"{fi.Length / 1048576.0:0.##} MB" : $"{Math.Max(1, fi.Length / 1024.0):0.#} KB") : "-";
        string sha = fi.Exists ? ComputeSha256(sourcePath) : "-";
        int orgs = 0, users = 0, dons = 0, reqs = 0, liqs = 0;
        if (ok)
        {
            using var conn = new SqliteConnection($"Data Source={sourcePath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            int CountSafe(string t)
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@n;";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("@n", t);
                if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) return 0;
                cmd.CommandText = $"SELECT COUNT(*) FROM {t};";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
            orgs = CountSafe("Organizations");
            users = CountSafe("Users");
            dons = CountSafe("Donations");
            reqs = CountSafe("ExpenseRequests");
            liqs = CountSafe("ExpenseLiquidations");
        }
        int pend = 0;
        try { pend = PendingCount(); } catch { }
        return new RestorePreviewInfo(ok, Path.GetFileName(sourcePath), sizeText, fi.Exists ? fi.LastWriteTime.ToString("MMM dd, yyyy h:mm tt") : "-",
            sha.Length > 16 ? sha[..16] + "..." : sha, orgs, users, dons, reqs, liqs, pend, summary);
    }

    public static (bool Passed, string Report) TestRestoreBackup(string sourcePath)
    {
        Guard.Require(Permission.RestoreBackups);
        var (ok, verifySummary) = VerifyBackupFile(sourcePath);
        if (!ok) return (false, verifySummary);

        string tempDb = Path.Combine(Path.GetTempPath(), $"ndfms_test_restore_{Guid.NewGuid():N}.db");
        try
        {
            File.Copy(sourcePath, tempDb, overwrite: true);
            using var conn = new SqliteConnection($"Data Source={tempDb};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            if (!(cmd.ExecuteScalar()?.ToString() ?? "").Equals("ok", StringComparison.OrdinalIgnoreCase))
                return (false, "Isolated test restore integrity check failed.");

            cmd.CommandText = "PRAGMA foreign_key_check;";
            using (var rdr = cmd.ExecuteReader())
            {
                if (rdr.Read()) return (false, $"Isolated foreign key violation on '{rdr.GetValue(0)}'.");
            }

            cmd.CommandText = "SELECT COALESCE(SUM(Amount),0) FROM Donations WHERE Status='Recorded';";
            decimal totalDons = Convert.ToDecimal(cmd.ExecuteScalar());
            cmd.CommandText = "SELECT COALESCE(SUM(Amount),0) FROM Disbursements;";
            decimal totalDisbs = Convert.ToDecimal(cmd.ExecuteScalar());
            return (true, $"Isolated test restore PASSED against temporary SQLite sandbox: {verifySummary} Financial totals readable (Donations: {Fmt.Peso(totalDons)}, Disbursed: {Fmt.Peso(totalDisbs)}). Live workspace untouched.");
        }
        catch (Exception ex)
        {
            return (false, ErrorHandler.ToUserMessage(ex, "Test Restore"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
        }
    }

    public static void BackupTo(string destPath, bool applyDailyRetention = true)
    {
        Guard.Require(Permission.ManageBackups);
        SqliteConnection.ClearAllPools();
        File.Copy(AppConfig.LocalDbPath, destPath, overwrite: true);
        var sha = ComputeSha256(destPath);
        var size = new FileInfo(destPath).Length;

        using var db = Db.Open();
        db.BackupHistory.Add(new BackupHistoryRecord
        {
            FileName = Path.GetFileName(destPath),
            DbType = "Local SQLite",
            CreatedByUser = Session.IsLoggedIn ? Session.FullName : "System",
            SchemaVersion = SchemaInfo.CurrentSchemaVersion,
            FileSizeBytes = size,
            Sha256Checksum = sha,
            VerificationResult = $"Verified SHA-256: {sha[..12]}...",
            Location = destPath,
            Succeeded = true,
            CreatedAt = DateTime.Now
        });
        Audit.Write(db, "Backup", "Database", null, $"Backed up local database to {Path.GetFileName(destPath)} (SHA-256 {sha[..12]})");
        db.SaveChanges();

        if (applyDailyRetention)
        {
            try
            {
                var managed = Directory.GetFiles(BackupFolder, "NDFMS_Backup_*.db")
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .Skip(7).ToList();
                foreach (var old in managed) old.Delete();
            }
            catch { }
        }
    }

    public static void RestoreFrom(string sourcePath)
    {
        Guard.Require(Permission.RestoreBackups);
        if (!File.Exists(sourcePath)) throw new BusinessException("Backup file not found.");
        var (ok, verifySummary) = VerifyBackupFile(sourcePath);
        if (!ok) throw new BusinessException(verifySummary);

        SaveSafetySnapshot("restore");
        SqliteConnection.ClearAllPools();
        try
        {
            File.Copy(sourcePath, AppConfig.LocalDbPath, overwrite: true);
            using var db = new AppDbContext(DbMode.Local, null);
            DbSchemaUpgrader.EnsureUpToDate(db);

            using (var conn = new SqliteConnection($"Data Source={AppConfig.LocalDbPath};Mode=ReadOnly"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA integrity_check;";
                if (!(cmd.ExecuteScalar()?.ToString() ?? "").Equals("ok", StringComparison.OrdinalIgnoreCase))
                    throw new BusinessException("Post-restore integrity check failed.");
                cmd.CommandText = "PRAGMA foreign_key_check;";
                using var rdr = cmd.ExecuteReader();
                if (rdr.Read())
                    throw new BusinessException($"Post-restore foreign key violation on '{rdr.GetValue(0)}'.");
            }

            Audit.Write(db, "Restore", "Database", null, $"Restored local database from {Path.GetFileName(sourcePath)}");
            db.SaveChanges();
        }
        catch (Exception ex)
        {
            AppLogger.Error("SyncService", ex, ErrorCategory.Backup, "Restore Backup");
            var snap = Path.Combine(AppConfig.SnapshotFolder, "auto_before_restore.db");
            if (File.Exists(snap))
            {
                SqliteConnection.ClearAllPools();
                File.Copy(snap, AppConfig.LocalDbPath, overwrite: true);
            }
            throw new BusinessException($"Restore aborted and rolled back safely: {ErrorHandler.ToUserMessage(ex, "Database Restore")}");
        }
    }
}

// =====================================================================================
//  DATABASE SEEDER (Roles, 1+ Account per Role, and Appendix E Worked Example)
// =====================================================================================
public static class SeedService
{
    public const string DefaultPassword = "Password123!";

    public static void EnsureSeeded()
    {
        using var db = new AppDbContext(DbMode.Local, null);
        DbSchemaUpgrader.EnsureUpToDate(db);

        if (db.Users.Any()) return;

        var pwHash = PasswordHasher.Hash(DefaultPassword);

        // 1. Level 1 Super Admin (OrgID = null)
        var superAdmin = new User
        {
            OrgID = null,
            RoleID = Roles.SuperAdmin,
            FullName = "Maria Santos",
            UserName = "superadmin",
            PasswordHash = pwHash,
            Status = "Active"
        };
        db.Users.Add(superAdmin);
        db.SaveChanges();

        // 2. Three NGOs (multi-tenant demonstration, including 1 Inactive)
        var hope = new Organization
        {
            OrgName = "Hope Foundation",
            Address = "128 Quezon Blvd, Davao City",
            ContactNo = "(082) 224-8810",
            ApprovalThreshold = 50_000.00m,
            Status = "Active"
        };
        var green = new Organization
        {
            OrgName = "Green Earth Relief PH",
            Address = "45 Roxas Ave, Davao City",
            ContactNo = "(082) 301-4420",
            ApprovalThreshold = 25_000.00m,
            Status = "Active"
        };
        var bayanihan = new Organization
        {
            OrgName = "Bayanihan Health Initiative",
            Address = "14 Bonifacio St, Cebu City",
            ContactNo = "(032) 412-9001",
            ApprovalThreshold = 30_000.00m,
            Status = "Inactive"
        };
        db.Organizations.AddRange(hope, green, bayanihan);
        db.SaveChanges();

        // Seed Anonymous Donor & Default Categories for all NGOs
        var anonHope = new Donor { OrgID = hope.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" };
        var anonGreen = new Donor { OrgID = green.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" };
        var anonBay = new Donor { OrgID = bayanihan.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" };
        db.Donors.AddRange(anonHope, anonGreen, anonBay);

        var hopeCats = OrgService.DefaultCategories.Select(c => new ExpenseCategory { OrgID = hope.OrgID, CategoryName = c, Status = "Active" }).ToList();
        hopeCats.Add(new ExpenseCategory { OrgID = hope.OrgID, CategoryName = "Medical Supplies", Status = "Active" });
        hopeCats.Add(new ExpenseCategory { OrgID = hope.OrgID, CategoryName = "Equipment Rental", Status = "Inactive" });
        var greenCats = OrgService.DefaultCategories.Select(c => new ExpenseCategory { OrgID = green.OrgID, CategoryName = c, Status = "Active" }).ToList();
        var bayCats = OrgService.DefaultCategories.Select(c => new ExpenseCategory { OrgID = bayanihan.OrgID, CategoryName = c, Status = "Active" }).ToList();
        db.ExpenseCategories.AddRange(hopeCats);
        db.ExpenseCategories.AddRange(greenCats);
        db.ExpenseCategories.AddRange(bayCats);
        db.SaveChanges();

        // 3. Users across Hope Foundation (including 1 Locked + 1 Inactive) and other NGOs
        var admin = new User { OrgID = hope.OrgID, RoleID = Roles.Administrator, FullName = "Carlo Reyes", UserName = "admin", PasswordHash = pwHash, Status = "Active" };
        var finance = new User { OrgID = hope.OrgID, RoleID = Roles.FinanceOfficer, FullName = "Jessa Mae Forrosuelo", UserName = "finance", PasswordHash = pwHash, Status = "Active" };
        var approver1 = new User { OrgID = hope.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Atty. Elena Cruz", UserName = "approver", PasswordHash = pwHash, Status = "Active" };
        var approver2 = new User { OrgID = hope.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Dr. Marco Villanueva", UserName = "approver2", PasswordHash = pwHash, Status = "Active" };
        var coordinator = new User { OrgID = hope.OrgID, RoleID = Roles.ProgramCoordinator, FullName = "Paolo Mendoza", UserName = "coordinator", PasswordHash = pwHash, Status = "Active" };
        var coordinator2 = new User { OrgID = hope.OrgID, RoleID = Roles.ProgramCoordinator, FullName = "Clarisse Bautista", UserName = "coordinator2", PasswordHash = pwHash, Status = "Active" };
        var lockedStaff = new User { OrgID = hope.OrgID, RoleID = Roles.ProgramCoordinator, FullName = "Mark Soriano", UserName = "staff.locked", PasswordHash = pwHash, Status = "Locked", FailedAttempts = 5 };
        var inactiveStaff = new User { OrgID = hope.OrgID, RoleID = Roles.FinanceOfficer, FullName = "Bea Aquino", UserName = "staff.inactive", PasswordHash = pwHash, Status = "Inactive" };

        var greenAdmin = new User { OrgID = green.OrgID, RoleID = Roles.Administrator, FullName = "Liza Navarro", UserName = "admin.green", PasswordHash = pwHash, Status = "Active" };
        var bayAdmin = new User { OrgID = bayanihan.OrgID, RoleID = Roles.Administrator, FullName = "Ramon Castillo", UserName = "admin.bayanihan", PasswordHash = pwHash, Status = "Active" };
        db.Users.AddRange(admin, finance, approver1, approver2, coordinator, coordinator2, lockedStaff, inactiveStaff, greenAdmin, bayAdmin);
        db.SaveChanges();

        // 4. Hope Foundation Donors (12 total including Anonymous)
        var d1 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Ayala Humanitarian Trust", ContactNo = "(02) 8848-5500", Email = "grants@ayalatrust.ph", Address = "Makati City", Status = "Active" };
        var d2 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Engr. Roberto Lim", ContactNo = "0917-555-0192", Email = "roberto.lim@email.ph", Address = "Davao City", Status = "Active" };
        var d3 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Metro Pacific Foundation", ContactNo = "(02) 8888-0888", Email = "relief@mpicfoundation.ph", Address = "BGC, Taguig", Status = "Active" };
        var d4 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "SM Foundation Inc.", ContactNo = "(02) 8857-0100", Email = "care@sm-foundation.org", Address = "Pasay City", Status = "Active" };
        var d5 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Dra. Teresa Evangelista", ContactNo = "0918-442-1180", Email = "teresa.ev@clinic.ph", Address = "Matina, Davao City", Status = "Active" };
        var d6 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Aboitiz Foundation", ContactNo = "(032) 411-1800", Email = "grants@aboitiz.com", Address = "Cebu City", Status = "Active" };
        var d7 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Atty. Gabriel Torres", ContactNo = "0920-771-4432", Email = "gtorres@law.ph", Address = "Buhangin, Davao City", Status = "Active" };
        var d8 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Jollibee Group Foundation", ContactNo = "(02) 8634-1111", Email = "feeding@jgf.org.ph", Address = "Ortigas, Pasig", Status = "Active" };
        var d9 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Sonia Del Rosario", ContactNo = "0919-884-2201", Email = "sonia.dr@mail.ph", Address = "Tagum City", Status = "Active" };
        var d10 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "San Miguel Foundation", ContactNo = "(02) 8632-3000", Email = "community@smc.ph", Address = "Mandaluyong City", Status = "Active" };
        var d11 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Victor Pangilinan", ContactNo = "0915-210-9876", Email = "vpangilinan@mail.ph", Address = "Panabo City", Status = "Inactive" };
        db.Donors.AddRange(d1, d2, d3, d4, d5, d6, d7, d8, d9, d10, d11);
        db.SaveChanges();

        // 5. Hope Foundation Programs (5 Active programs, including 1 Low-Balance program)
        var yr = DateTime.Today.Year;
        var feeding = new Models.Program { OrgID = hope.OrgID, ProgramCode = "FEED-01", ProgramName = "Feeding Program", Description = "Daily community nutrition and school feeding drive", StartDate = new DateTime(yr, 1, 10), Status = "Active" };
        var scholar = new Models.Program { OrgID = hope.OrgID, ProgramCode = "SCHOL-02", ProgramName = "Scholarship Program", Description = "Tuition and school supplies assistance for scholars", StartDate = new DateTime(yr, 1, 15), Status = "Active" };
        var relief = new Models.Program { OrgID = hope.OrgID, ProgramCode = "RELIEF-03", ProgramName = "Disaster Relief Kit Drive", Description = "Emergency food packs and hygiene kits", StartDate = new DateTime(yr, 2, 1), Status = "Active" };
        var medical = new Models.Program { OrgID = hope.OrgID, ProgramCode = "MED-04", ProgramName = "Mobile Medical Mission", Description = "Barangay health checkups and essential medicine", StartDate = new DateTime(yr, 2, 12), Status = "Active" };
        var water = new Models.Program { OrgID = hope.OrgID, ProgramCode = "WATER-05", ProgramName = "Clean Water Access", Description = "Community filtration stations and water tanks", StartDate = new DateTime(yr, 3, 1), Status = "Active" };
        db.Programs.AddRange(feeding, scholar, relief, medical, water);
        db.SaveChanges();

        // Assign Coordinators
        db.ProgramCoordinators.AddRange(
            new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = feeding.ProgramID, UserID = coordinator.UserID, AssignedBy = admin.UserID, DateAssigned = DateTime.Today.AddDays(-45), Status = "Active" },
            new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = scholar.ProgramID, UserID = coordinator.UserID, AssignedBy = admin.UserID, DateAssigned = DateTime.Today.AddDays(-45), Status = "Active" },
            new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = medical.ProgramID, UserID = coordinator.UserID, AssignedBy = admin.UserID, DateAssigned = DateTime.Today.AddDays(-30), Status = "Active" },
            new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = relief.ProgramID, UserID = coordinator2.UserID, AssignedBy = admin.UserID, DateAssigned = DateTime.Today.AddDays(-28), Status = "Active" },
            new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = water.ProgramID, UserID = coordinator2.UserID, AssignedBy = admin.UserID, DateAssigned = DateTime.Today.AddDays(-20), Status = "Active" }
        );
        db.SaveChanges();

        // 6. 12 Cash Donations (Restricted, General, Anonymous, and 1 Voided)
        var dn1 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0001", DonorID = d1.DonorID, RecordedBy = finance.UserID, Amount = 100_000.00m, DonationDate = DateTime.Today.AddDays(-42), Classification = "Restricted", DesignatedProgramID = feeding.ProgramID, Status = "Recorded", Remarks = "Q1 Community Feeding Grant" };
        var dn2 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0002", DonorID = d2.DonorID, RecordedBy = finance.UserID, Amount = 60_000.00m, DonationDate = DateTime.Today.AddDays(-38), Classification = "General", DesignatedProgramID = null, Status = "Recorded", Remarks = "Unrestricted cash gift" };
        var dn3 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0003", DonorID = d3.DonorID, RecordedBy = finance.UserID, Amount = 50_000.00m, DonationDate = DateTime.Today.AddDays(-34), Classification = "General", DesignatedProgramID = null, Status = "Recorded", Remarks = "General operations and emergency pool" };
        var dn4 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0004", DonorID = d4.DonorID, RecordedBy = finance.UserID, Amount = 80_000.00m, DonationDate = DateTime.Today.AddDays(-30), Classification = "Restricted", DesignatedProgramID = scholar.ProgramID, Status = "Recorded", Remarks = "Annual scholar tuition support" };
        var dn5 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0005", DonorID = d5.DonorID, RecordedBy = finance.UserID, Amount = 40_000.00m, DonationDate = DateTime.Today.AddDays(-26), Classification = "Restricted", DesignatedProgramID = medical.ProgramID, Status = "Recorded", Remarks = "Medicine & medical outreach fund" };
        var dn6 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0006", DonorID = anonHope.DonorID, RecordedBy = finance.UserID, Amount = 25_000.00m, DonationDate = DateTime.Today.AddDays(-22), Classification = "General", DesignatedProgramID = null, Status = "Recorded", Remarks = "Walk-in cash donation" };
        var dn7 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0007", DonorID = d6.DonorID, RecordedBy = finance.UserID, Amount = 75_000.00m, DonationDate = DateTime.Today.AddDays(-18), Classification = "Restricted", DesignatedProgramID = water.ProgramID, Status = "Recorded", Remarks = "Clean water filtration grant" };
        var dn8 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0008", DonorID = d7.DonorID, RecordedBy = finance.UserID, Amount = 15_000.00m, DonationDate = DateTime.Today.AddDays(-14), Classification = "General", DesignatedProgramID = null, Status = "Voided", VoidReason = "Duplicate entry during batch encoding" };
        var dn9 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0009", DonorID = d8.DonorID, RecordedBy = finance.UserID, Amount = 90_000.00m, DonationDate = DateTime.Today.AddDays(-11), Classification = "Restricted", DesignatedProgramID = feeding.ProgramID, Status = "Recorded", Remarks = "School feeding partnership" };
        var dn10 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0010", DonorID = d9.DonorID, RecordedBy = finance.UserID, Amount = 30_000.00m, DonationDate = DateTime.Today.AddDays(-8), Classification = "General", DesignatedProgramID = null, Status = "Recorded", Remarks = "Flexible community fund" };
        var dn11 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0011", DonorID = d10.DonorID, RecordedBy = finance.UserID, Amount = 65_000.00m, DonationDate = DateTime.Today.AddDays(-4), Classification = "Restricted", DesignatedProgramID = relief.ProgramID, Status = "Recorded", Remarks = "Typhoon readiness kits" };
        var dn12 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0012", DonorID = anonHope.DonorID, RecordedBy = finance.UserID, Amount = 20_000.00m, DonationDate = DateTime.Today.AddDays(-1), Classification = "General", DesignatedProgramID = null, Status = "Recorded", Remarks = "Community collection box" };
        db.Donations.AddRange(dn1, dn2, dn3, dn4, dn5, dn6, dn7, dn8, dn9, dn10, dn11, dn12);
        db.SaveChanges();

        // Fund Allocations (Auto + Manual + 1 Reversed)
        db.FundAllocations.AddRange(
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn1.DonationID, ProgramID = feeding.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 100_000.00m, AllocationDate = dn1.DonationDate, AllocationType = "Auto", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn2.DonationID, ProgramID = feeding.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 40_000.00m, AllocationDate = dn2.DonationDate, AllocationType = "Manual", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn2.DonationID, ProgramID = scholar.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 20_000.00m, AllocationDate = dn2.DonationDate, AllocationType = "Manual", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn3.DonationID, ProgramID = relief.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 15_000.00m, AllocationDate = dn3.DonationDate, AllocationType = "Manual", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn3.DonationID, ProgramID = medical.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 10_000.00m, AllocationDate = dn3.DonationDate.AddDays(1), AllocationType = "Manual", Status = "Reversed", ReverseReason = "Reallocated to priority water program" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn4.DonationID, ProgramID = scholar.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 80_000.00m, AllocationDate = dn4.DonationDate, AllocationType = "Auto", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn5.DonationID, ProgramID = medical.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 40_000.00m, AllocationDate = dn5.DonationDate, AllocationType = "Auto", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn6.DonationID, ProgramID = water.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 15_000.00m, AllocationDate = dn6.DonationDate, AllocationType = "Manual", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn7.DonationID, ProgramID = water.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 75_000.00m, AllocationDate = dn7.DonationDate, AllocationType = "Auto", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn9.DonationID, ProgramID = feeding.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 90_000.00m, AllocationDate = dn9.DonationDate, AllocationType = "Auto", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn10.DonationID, ProgramID = scholar.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 10_000.00m, AllocationDate = dn10.DonationDate, AllocationType = "Manual", Status = "Active" },
            new FundAllocation { OrgID = hope.OrgID, DonationID = dn11.DonationID, ProgramID = relief.ProgramID, AllocatedBy = finance.UserID, AllocatedAmount = 65_000.00m, AllocationDate = dn11.DonationDate, AllocationType = "Auto", Status = "Active" }
        );
        db.SaveChanges();

        // 7. 13 Expense Requests covering all statuses & both coordinators
        int catSupplies = hopeCats.First(c => c.CategoryName == "Supplies").CategoryID;
        int catFood = hopeCats.First(c => c.CategoryName == "Food").CategoryID;
        int catTranspo = hopeCats.First(c => c.CategoryName == "Transportation").CategoryID;
        int catHonorarium = hopeCats.First(c => c.CategoryName == "Honorarium").CategoryID;
        int catMed = hopeCats.First(c => c.CategoryName == "Medical Supplies").CategoryID;
        int catVenue = hopeCats.First(c => c.CategoryName == "Venue and Logistics").CategoryID;

        var er1 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0001", ProgramID = feeding.ProgramID, CategoryID = catSupplies, RequestedBy = coordinator.UserID, Amount = 30_000.00m, Purpose = "Kitchen utensils and food storage containers", DateRequested = DateTime.Today.AddDays(-28), RequiredApprovals = 1, Status = "Disbursed" };
        var er2 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0002", ProgramID = feeding.ProgramID, CategoryID = catFood, RequestedBy = coordinator.UserID, Amount = 70_000.00m, Purpose = "Bulk rice, protein packs, and produce for 2 months", DateRequested = DateTime.Today.AddDays(-12), RequiredApprovals = 2, Status = "Partially Approved" };
        var er3 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0003", ProgramID = scholar.ProgramID, CategoryID = catSupplies, RequestedBy = coordinator.UserID, Amount = 12_000.00m, Purpose = "Notebooks, uniforms, and backpacks for 40 scholars", DateRequested = DateTime.Today.AddDays(-10), RequiredApprovals = 1, Status = "Approved" };
        var er4 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0004", ProgramID = feeding.ProgramID, CategoryID = catTranspo, RequestedBy = coordinator.UserID, Amount = 8_500.00m, Purpose = "Truck rental for barangay feeding distribution", DateRequested = DateTime.Today.AddDays(-2), RequiredApprovals = 1, Status = "Pending" };
        var er5 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0005", ProgramID = medical.ProgramID, CategoryID = catMed, RequestedBy = coordinator.UserID, Amount = 36_000.00m, Purpose = "Vitamins, antibiotics, and blood pressure kits (leaves MED-04 at 10% low balance)", DateRequested = DateTime.Today.AddDays(-20), RequiredApprovals = 1, Status = "Disbursed" };
        var er6 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0006", ProgramID = scholar.ProgramID, CategoryID = catHonorarium, RequestedBy = coordinator.UserID, Amount = 18_000.00m, Purpose = "Tutoring honorarium for weekend review classes", DateRequested = DateTime.Today.AddDays(-17), RequiredApprovals = 1, Status = "Disbursed" };
        var er7 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0007", ProgramID = water.ProgramID, CategoryID = catSupplies, RequestedBy = coordinator2.UserID, Amount = 55_000.00m, Purpose = "Ceramic water filters and stainless storage tanks", DateRequested = DateTime.Today.AddDays(-14), RequiredApprovals = 2, Status = "Disbursed" };
        var er8 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0008", ProgramID = relief.ProgramID, CategoryID = catFood, RequestedBy = coordinator2.UserID, Amount = 24_000.00m, Purpose = "Canned goods and bottled water for 200 family packs", DateRequested = DateTime.Today.AddDays(-7), RequiredApprovals = 1, Status = "Approved" };
        var er9 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0009", ProgramID = scholar.ProgramID, CategoryID = catVenue, RequestedBy = coordinator.UserID, Amount = 6_500.00m, Purpose = "Barangay hall rental for scholar orientation", DateRequested = DateTime.Today.AddDays(-9), RequiredApprovals = 1, Status = "Rejected" };
        var er10 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0010", ProgramID = feeding.ProgramID, CategoryID = catFood, RequestedBy = coordinator.UserID, Amount = 5_000.00m, Purpose = "Cancelled duplicate snack order", DateRequested = DateTime.Today.AddDays(-6), RequiredApprovals = 1, Status = "Cancelled" };
        var er11 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0011", ProgramID = scholar.ProgramID, CategoryID = catFood, RequestedBy = coordinator.UserID, Amount = 52_000.00m, Purpose = "Semester meal allowance for 50 college scholars", DateRequested = DateTime.Today.AddDays(-4), RequiredApprovals = 2, Status = "Partially Approved" };
        var er12 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0012", ProgramID = feeding.ProgramID, CategoryID = catFood, RequestedBy = coordinator.UserID, Amount = 58_000.00m, Purpose = "Q2 community kitchen dry goods replenishment", DateRequested = DateTime.Today.AddDays(-1), RequiredApprovals = 2, Status = "Pending" };
        var er13 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0013", ProgramID = relief.ProgramID, CategoryID = catTranspo, RequestedBy = coordinator2.UserID, Amount = 9_200.00m, Purpose = "Fuel and van dispatch for coastal barangays", DateRequested = DateTime.Today, RequiredApprovals = 1, Status = "Pending" };
        db.ExpenseRequests.AddRange(er1, er2, er3, er4, er5, er6, er7, er8, er9, er10, er11, er12, er13);
        db.SaveChanges();

        db.ExpenseApprovals.AddRange(
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er1.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-27), Remarks = "Verified quotation; within threshold." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er2.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-11), Remarks = "Step 1 cleared; awaiting 2nd Approving Officer." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er3.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-9), Remarks = "Approved for scholar kit release." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er5.RequestID, ApproverID = approver2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-19), Remarks = "Approved medical mission supplies." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er6.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-16), Remarks = "Approved tutor honoraria." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er7.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-13), Remarks = "Step 1 verified supplier specs." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er7.RequestID, ApproverID = approver2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-12), Remarks = "Step 2 final approval granted." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er8.RequestID, ApproverID = approver2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-6), Remarks = "Approved for relief pack assembly." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er9.RequestID, ApproverID = approver1.UserID, StepNo = 1, Decision = "Rejected", DecisionDate = DateTime.Now.AddDays(-8), Remarks = "Use partner school auditorium at zero rental cost." },
            new ExpenseApproval { OrgID = hope.OrgID, RequestID = er11.RequestID, ApproverID = approver2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-3), Remarks = "Step 1 cleared; awaiting 2nd Approving Officer." }
        );

        db.Disbursements.AddRange(
            new Disbursement { OrgID = hope.OrgID, RequestID = er1.RequestID, ReleasedBy = finance.UserID, Amount = 30_000.00m, DisbursementDate = DateTime.Today.AddDays(-26), VoucherNo = $"CV-{yr}-0001", Remarks = "Cash released to coordinator" },
            new Disbursement { OrgID = hope.OrgID, RequestID = er5.RequestID, ReleasedBy = finance.UserID, Amount = 36_000.00m, DisbursementDate = DateTime.Today.AddDays(-18), VoucherNo = $"CV-{yr}-0002", Remarks = "Released for pharmacy purchase" },
            new Disbursement { OrgID = hope.OrgID, RequestID = er6.RequestID, ReleasedBy = finance.UserID, Amount = 18_000.00m, DisbursementDate = DateTime.Today.AddDays(-15), VoucherNo = $"CV-{yr}-0003", Remarks = "Tutor payroll released" },
            new Disbursement { OrgID = hope.OrgID, RequestID = er7.RequestID, ReleasedBy = finance.UserID, Amount = 55_000.00m, DisbursementDate = DateTime.Today.AddDays(-11), VoucherNo = $"CV-{yr}-0004", Remarks = "Water filtration equipment paid" }
        );

        Audit.Write(db, "Create", "Organizations", hope.OrgID, "Initial system seed completed across all roles", hope.OrgID, superAdmin.UserID);
        Audit.Write(db, "Login", "Users", finance.UserID, "finance logged in as Finance Officer", hope.OrgID, finance.UserID);
        Audit.Write(db, "Create", "Donations", dn1.DonationID, $"Recorded Restricted donation DN-{yr}-0001 (₱100,000.00)", hope.OrgID, finance.UserID);
        Audit.Write(db, "Approve", "ExpenseRequests", er7.RequestID, $"Approved ER-{yr}-0007 (Step 2 of 2) -> Approved", hope.OrgID, approver2.UserID);
        Audit.Write(db, "Disburse", "Disbursements", 4, $"Disbursed ₱55,000.00 for ER-{yr}-0007 (Voucher CV-{yr}-0004)", hope.OrgID, finance.UserID);
        Audit.Write(db, "Reject", "ExpenseRequests", er9.RequestID, $"Rejected ER-{yr}-0009 at Step 1/1", hope.OrgID, approver1.UserID);
        db.SaveChanges();

        EnsureRichDemoData();
        EnsureCompleteDemoPortfolio();
        // Attempt initial background sync to Cloud SQL Server
        try { SyncService.SyncNow(allowSystemAuto: true); } catch { /* stays Pending locally if offline */ }
    }

    /// <summary>Idempotent demo dataset enrichment across Hope Foundation & Green Earth Relief PH.</summary>
    public static void EnsureRichDemoData()
    {
        AppDbContext.OnLocalDataChanged ??= ConnectivityService.NotifyLocalChange;

        using var db = new AppDbContext(DbMode.Local, null);
        var hope = db.Organizations.FirstOrDefault(o => o.OrgName == "Hope Foundation");
        var yr = DateTime.Today.Year;

        if (hope != null)
        {
            var hopeFinance = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.FinanceOfficer);
            var hopeApprover = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.ApprovingOfficer);
            var hopeCoord = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.ProgramCoordinator);
            var hopeDonor = db.Donors.FirstOrDefault(d => d.OrgID == hope.OrgID && d.DonorType != "Anonymous");
            var feeding = db.Programs.FirstOrDefault(p => p.OrgID == hope.OrgID && p.ProgramCode == "FEED-01");
            var supplyCat = db.ExpenseCategories.FirstOrDefault(c => c.OrgID == hope.OrgID && c.CategoryName == "Supplies");

            // Closed historical program SCHOL-00 (Fund Balance = 0.00)
            if (hopeFinance != null && hopeApprover != null && hopeCoord != null && hopeDonor != null && supplyCat != null
                && !db.Programs.Any(p => p.OrgID == hope.OrgID && p.ProgramCode == "SCHOL-00"))
            {
                var closedProg = new Models.Program
                {
                    OrgID = hope.OrgID,
                    ProgramCode = "SCHOL-00",
                    ProgramName = $"{yr - 1} Back-to-School Drive",
                    Description = "Completed prior-year school kit campaign (closed with ₱0.00 balance)",
                    StartDate = new DateTime(yr - 1, 6, 1),
                    EndDate = new DateTime(yr - 1, 10, 15),
                    Status = "Closed"
                };
                db.Programs.Add(closedProg);
                db.SaveChanges();

                var histDn = new Donation
                {
                    OrgID = hope.OrgID,
                    ReferenceNo = $"DN-{yr - 1}-0099",
                    DonorID = hopeDonor.DonorID,
                    RecordedBy = hopeFinance.UserID,
                    Amount = 45_000.00m,
                    DonationDate = new DateTime(yr - 1, 6, 5),
                    Classification = "Restricted",
                    DesignatedProgramID = closedProg.ProgramID,
                    Status = "Recorded",
                    Remarks = "Prior-year school kit grant"
                };
                db.Donations.Add(histDn);
                db.SaveChanges();

                db.FundAllocations.Add(new FundAllocation
                {
                    OrgID = hope.OrgID,
                    DonationID = histDn.DonationID,
                    ProgramID = closedProg.ProgramID,
                    AllocatedBy = hopeFinance.UserID,
                    AllocatedAmount = 45_000.00m,
                    AllocationDate = histDn.DonationDate,
                    AllocationType = "Auto",
                    Status = "Active"
                });

                var histReq = new ExpenseRequest
                {
                    OrgID = hope.OrgID,
                    RequestNo = $"ER-{yr - 1}-0099",
                    ProgramID = closedProg.ProgramID,
                    CategoryID = supplyCat.CategoryID,
                    RequestedBy = hopeCoord.UserID,
                    Amount = 45_000.00m,
                    Purpose = "Complete school supply kits for 90 students",
                    DateRequested = new DateTime(yr - 1, 6, 18),
                    RequiredApprovals = 1,
                    Status = "Disbursed"
                };
                db.ExpenseRequests.Add(histReq);
                db.SaveChanges();

                db.ExpenseApprovals.Add(new ExpenseApproval
                {
                    OrgID = hope.OrgID,
                    RequestID = histReq.RequestID,
                    ApproverID = hopeApprover.UserID,
                    StepNo = 1,
                    Decision = "Approved",
                    DecisionDate = new DateTime(yr - 1, 6, 20),
                    Remarks = "Approved final prior-year distribution"
                });
                db.Disbursements.Add(new Disbursement
                {
                    OrgID = hope.OrgID,
                    RequestID = histReq.RequestID,
                    ReleasedBy = hopeFinance.UserID,
                    Amount = 45_000.00m,
                    DisbursementDate = new DateTime(yr - 1, 6, 22),
                    VoucherNo = $"CV-{yr - 1}-0099",
                    Remarks = "Full campaign release before closing"
                });
                db.SaveChanges();
            }

            // Multi-month donation history for timeline chart depth
            if (hopeFinance != null && hopeDonor != null && feeding != null
                && !db.Donations.Any(d => d.OrgID == hope.OrgID && d.ReferenceNo == $"DN-{yr}-0013"))
            {
                db.Donations.Add(new Donation
                {
                    OrgID = hope.OrgID,
                    ReferenceNo = $"DN-{yr}-0013",
                    DonorID = hopeDonor.DonorID,
                    RecordedBy = hopeFinance.UserID,
                    Amount = 55_000.00m,
                    DonationDate = DateTime.Today.AddDays(-65),
                    Classification = "General",
                    Status = "Recorded",
                    Remarks = "Early quarter unrestricted reserve contribution"
                });
                var dn14 = new Donation
                {
                    OrgID = hope.OrgID,
                    ReferenceNo = $"DN-{yr}-0014",
                    DonorID = hopeDonor.DonorID,
                    RecordedBy = hopeFinance.UserID,
                    Amount = 45_000.00m,
                    DonationDate = DateTime.Today.AddDays(-52),
                    Classification = "Restricted",
                    DesignatedProgramID = feeding.ProgramID,
                    Status = "Recorded",
                    Remarks = "Community nutrition kick-off grant"
                };
                db.Donations.Add(dn14);
                db.SaveChanges();

                db.FundAllocations.Add(new FundAllocation
                {
                    OrgID = hope.OrgID,
                    DonationID = dn14.DonationID,
                    ProgramID = feeding.ProgramID,
                    AllocatedBy = hopeFinance.UserID,
                    AllocatedAmount = 45_000.00m,
                    AllocationDate = dn14.DonationDate,
                    AllocationType = "Auto",
                    Status = "Active"
                });
                db.SaveChanges();
            }
        }

        // Enrich Green Earth Relief PH (2nd Active NGO) so logging in as green staff shows complete multi-tenant workflow
        var green = db.Organizations.FirstOrDefault(o => o.OrgName == "Green Earth Relief PH");
        var greenAdmin = green != null ? db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.RoleID == Roles.Administrator) : null;
        if (green != null && !db.Users.Any(u => u.UserName == "finance.green"))
        {
            var pwHash = PasswordHasher.Hash(DefaultPassword);
            var gFin = new User { OrgID = green.OrgID, RoleID = Roles.FinanceOfficer, FullName = "Hannah Morales", UserName = "finance.green", PasswordHash = pwHash, Status = "Active" };
            var gApp1 = new User { OrgID = green.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Atty. Noel Pangilinan", UserName = "approver.green", PasswordHash = pwHash, Status = "Active" };
            var gApp2 = new User { OrgID = green.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Engr. Sofia Gomez", UserName = "approver2.green", PasswordHash = pwHash, Status = "Active" };
            var gCoord = new User { OrgID = green.OrgID, RoleID = Roles.ProgramCoordinator, FullName = "Miguel Tan", UserName = "coord.green", PasswordHash = pwHash, Status = "Active" };
            db.Users.AddRange(gFin, gApp1, gApp2, gCoord);
            db.SaveChanges();

            var gd1 = new Donor { OrgID = green.OrgID, DonorType = "Organization", DonorName = "Mindanao Eco Partners", ContactNo = "(082) 291-7710", Email = "grants@mindanaoeco.ph", Address = "Davao City", Status = "Active" };
            var gd2 = new Donor { OrgID = green.OrgID, DonorType = "Individual", DonorName = "Engr. Mateo Cruz", ContactNo = "0917-820-4411", Email = "mateo.cruz@email.ph", Address = "Tagum City", Status = "Active" };
            var gd3 = new Donor { OrgID = green.OrgID, DonorType = "Organization", DonorName = "Pacific Solar Corp.", ContactNo = "(02) 8551-2200", Email = "csr@pacificsolar.ph", Address = "Makati City", Status = "Active" };
            var gd4 = new Donor { OrgID = green.OrgID, DonorType = "Organization", DonorName = "Davao Green Coalition", ContactNo = "(082) 227-9045", Email = "info@davaogreen.org", Address = "Davao City", Status = "Active" };
            db.Donors.AddRange(gd1, gd2, gd3, gd4);
            db.SaveChanges();

            var gp1 = new Models.Program { OrgID = green.OrgID, ProgramCode = "REFOREST-01", ProgramName = "Watershed Reforestation", Description = "Native tree planting across upland watersheds", StartDate = DateTime.Today.AddDays(-60), Status = "Active" };
            var gp2 = new Models.Program { OrgID = green.OrgID, ProgramCode = "COAST-02", ProgramName = "Coastal Mangrove Care", Description = "Mangrove nursery and shoreline cleanup drives", StartDate = DateTime.Today.AddDays(-45), Status = "Active" };
            var gp3 = new Models.Program { OrgID = green.OrgID, ProgramCode = "SOLAR-03", ProgramName = "Barangay Solar Lighting", Description = "Solar streetlamp kits for off-grid communities", StartDate = DateTime.Today.AddDays(-25), Status = "Active" };
            db.Programs.AddRange(gp1, gp2, gp3);
            db.SaveChanges();

            int assignedBy = greenAdmin?.UserID ?? gFin.UserID;
            db.ProgramCoordinators.AddRange(
                new ProgramCoordinator { OrgID = green.OrgID, ProgramID = gp1.ProgramID, UserID = gCoord.UserID, AssignedBy = assignedBy, DateAssigned = DateTime.Today.AddDays(-40), Status = "Active" },
                new ProgramCoordinator { OrgID = green.OrgID, ProgramID = gp2.ProgramID, UserID = gCoord.UserID, AssignedBy = assignedBy, DateAssigned = DateTime.Today.AddDays(-40), Status = "Active" },
                new ProgramCoordinator { OrgID = green.OrgID, ProgramID = gp3.ProgramID, UserID = gCoord.UserID, AssignedBy = assignedBy, DateAssigned = DateTime.Today.AddDays(-20), Status = "Active" }
            );

            var gdn1 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0001", DonorID = gd1.DonorID, RecordedBy = gFin.UserID, Amount = 120_000.00m, DonationDate = DateTime.Today.AddDays(-48), Classification = "Restricted", DesignatedProgramID = gp1.ProgramID, Status = "Recorded", Remarks = "Seedling nursery fund" };
            var gdn2 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0002", DonorID = gd2.DonorID, RecordedBy = gFin.UserID, Amount = 50_000.00m, DonationDate = DateTime.Today.AddDays(-33), Classification = "General", Status = "Recorded", Remarks = "Flexible field operations support" };
            var gdn3 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0003", DonorID = gd3.DonorID, RecordedBy = gFin.UserID, Amount = 95_000.00m, DonationDate = DateTime.Today.AddDays(-21), Classification = "Restricted", DesignatedProgramID = gp3.ProgramID, Status = "Recorded", Remarks = "Solar lighting equipment grant" };
            var gdn4 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0004", DonorID = gd4.DonorID, RecordedBy = gFin.UserID, Amount = 45_000.00m, DonationDate = DateTime.Today.AddDays(-11), Classification = "Restricted", DesignatedProgramID = gp2.ProgramID, Status = "Recorded", Remarks = "Coastal mangrove drive" };
            var gdn5 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0005", DonorID = gd1.DonorID, RecordedBy = gFin.UserID, Amount = 35_000.00m, DonationDate = DateTime.Today.AddDays(-3), Classification = "General", Status = "Recorded", Remarks = "Emergency environmental reserve" };
            db.Donations.AddRange(gdn1, gdn2, gdn3, gdn4, gdn5);
            db.SaveChanges();

            db.FundAllocations.AddRange(
                new FundAllocation { OrgID = green.OrgID, DonationID = gdn1.DonationID, ProgramID = gp1.ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 120_000.00m, AllocationDate = gdn1.DonationDate, AllocationType = "Auto", Status = "Active" },
                new FundAllocation { OrgID = green.OrgID, DonationID = gdn2.DonationID, ProgramID = gp2.ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 30_000.00m, AllocationDate = gdn2.DonationDate, AllocationType = "Manual", Status = "Active" },
                new FundAllocation { OrgID = green.OrgID, DonationID = gdn3.DonationID, ProgramID = gp3.ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 95_000.00m, AllocationDate = gdn3.DonationDate, AllocationType = "Auto", Status = "Active" },
                new FundAllocation { OrgID = green.OrgID, DonationID = gdn4.DonationID, ProgramID = gp2.ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 45_000.00m, AllocationDate = gdn4.DonationDate, AllocationType = "Auto", Status = "Active" }
            );
            db.SaveChanges();

            var gCats = db.ExpenseCategories.Where(c => c.OrgID == green.OrgID && c.Status == "Active").ToList();
            int gSup = (gCats.FirstOrDefault(c => c.CategoryName == "Supplies") ?? gCats[0]).CategoryID;
            int gTrn = (gCats.FirstOrDefault(c => c.CategoryName == "Transportation") ?? gCats[0]).CategoryID;

            var ger1 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0001", ProgramID = gp1.ProgramID, CategoryID = gSup, RequestedBy = gCoord.UserID, Amount = 40_000.00m, Purpose = "Native seedlings, polybags, and planting tools", DateRequested = DateTime.Today.AddDays(-24), RequiredApprovals = 2, Status = "Disbursed" };
            var ger2 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0002", ProgramID = gp3.ProgramID, CategoryID = gSup, RequestedBy = gCoord.UserID, Amount = 32_000.00m, Purpose = "16 solar LED lamp posts and mounting brackets", DateRequested = DateTime.Today.AddDays(-10), RequiredApprovals = 2, Status = "Partially Approved" };
            var ger3 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0003", ProgramID = gp2.ProgramID, CategoryID = gTrn, RequestedBy = gCoord.UserID, Amount = 14_000.00m, Purpose = "Boat charter and coastal volunteer logistics", DateRequested = DateTime.Today.AddDays(-6), RequiredApprovals = 1, Status = "Approved" };
            var ger4 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0004", ProgramID = gp1.ProgramID, CategoryID = gTrn, RequestedBy = gCoord.UserID, Amount = 11_500.00m, Purpose = "4x4 hauling truck for upland tree planting", DateRequested = DateTime.Today.AddDays(-1), RequiredApprovals = 1, Status = "Pending" };
            db.ExpenseRequests.AddRange(ger1, ger2, ger3, ger4);
            db.SaveChanges();

            db.ExpenseApprovals.AddRange(
                new ExpenseApproval { OrgID = green.OrgID, RequestID = ger1.RequestID, ApproverID = gApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-23), Remarks = "Verified nursery quotation" },
                new ExpenseApproval { OrgID = green.OrgID, RequestID = ger1.RequestID, ApproverID = gApp2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-22), Remarks = "Final approval granted" },
                new ExpenseApproval { OrgID = green.OrgID, RequestID = ger2.RequestID, ApproverID = gApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-9), Remarks = "Step 1 verified hardware specs" },
                new ExpenseApproval { OrgID = green.OrgID, RequestID = ger3.RequestID, ApproverID = gApp2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-5), Remarks = "Approved coastal dispatch" }
            );
            db.Disbursements.Add(new Disbursement
            {
                OrgID = green.OrgID,
                RequestID = ger1.RequestID,
                ReleasedBy = gFin.UserID,
                Amount = 40_000.00m,
                DisbursementDate = DateTime.Today.AddDays(-21),
                VoucherNo = $"CV-{yr}-0001",
                Remarks = "Seedling nursery batch 1 paid"
            });
            Audit.Write(db, "Create", "Organizations", green.OrgID, "Populated full multi-role workflow dataset for Green Earth Relief PH", green.OrgID, greenAdmin?.UserID ?? gFin.UserID);
            db.SaveChanges();
        }
    }

    /// <summary>Idempotent deep multi-NGO portfolio seeding with complete donor/staff info, 6-month inflow timeline, 7-day audit logs, and full approvals/disbursements.</summary>
    public static void EnsureCompleteDemoPortfolio()
    {
        AppDbContext.OnLocalDataChanged ??= ConnectivityService.NotifyLocalChange;

        using var db = new AppDbContext(DbMode.Local, null);
        var yr = DateTime.Today.Year;
        var pwHash = PasswordHasher.Hash(DefaultPassword);
        var superAdmin = db.Users.FirstOrDefault(u => u.RoleID == Roles.SuperAdmin);

        // 1. Hope Foundation deep expansion
        var hope = db.Organizations.FirstOrDefault(o => o.OrgName == "Hope Foundation");
        if (hope != null && !db.Programs.Any(p => p.OrgID == hope.OrgID && p.ProgramCode == "LIVELI-06"))
        {
            var hopeAdmin = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.Administrator);
            var hopeFin = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.FinanceOfficer);
            var app1 = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.UserName == "approver")
                ?? db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.ApprovingOfficer);
            var app2 = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.UserName == "approver2") ?? app1;
            var coord1 = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.UserName == "coordinator")
                ?? db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.RoleID == Roles.ProgramCoordinator);
            var coord2 = db.Users.FirstOrDefault(u => u.OrgID == hope.OrgID && u.UserName == "coordinator2") ?? coord1;

            var feeding = db.Programs.FirstOrDefault(p => p.OrgID == hope.OrgID && p.ProgramCode == "FEED-01");
            var scholar = db.Programs.FirstOrDefault(p => p.OrgID == hope.OrgID && p.ProgramCode == "SCHOL-02");
            var relief = db.Programs.FirstOrDefault(p => p.OrgID == hope.OrgID && p.ProgramCode == "RELIEF-03");
            var water = db.Programs.FirstOrDefault(p => p.OrgID == hope.OrgID && p.ProgramCode == "WATER-05");
            var cats = db.ExpenseCategories.Where(c => c.OrgID == hope.OrgID && c.Status == "Active").ToList();

            if (hopeFin != null && app1 != null && app2 != null && coord1 != null && coord2 != null && cats.Count > 0)
            {
                int CatId(string name) => (cats.FirstOrDefault(c => c.CategoryName == name) ?? cats[0]).CategoryID;
                int catSup = CatId("Supplies");
                int catFood = CatId("Food");
                int catTrn = CatId("Transportation");
                int catHon = CatId("Honorarium");
                int catVen = CatId("Venue and Logistics");
                int catMed = CatId("Medical Supplies");

                // Add 6 complete Donors
                var d12 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "BPI Foundation Inc.", ContactNo = "(02) 8246-6400", Email = "grants@bpifoundation.org", Address = "Ayala Ave, Makati City", Status = "Active" };
                var d13 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Dra. Clarita Villanueva", ContactNo = "0917-632-4490", Email = "clarita.v@health.ph", Address = "Matina Crossing, Davao City", Status = "Active" };
                var d14 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Globe Bridging Communities", ContactNo = "(02) 7730-1000", Email = "care@globe.com.ph", Address = "BGC, Taguig City", Status = "Active" };
                var d15 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Cong. Enrique Bautista", ContactNo = "0918-911-3402", Email = "office@ebautista.ph", Address = "Panabo City, Davao del Norte", Status = "Active" };
                var d16 = new Donor { OrgID = hope.OrgID, DonorType = "Organization", DonorName = "Cebuana Lhuillier Foundation", ContactNo = "(02) 8779-9800", Email = "partners@clfi.ph", Address = "Makati City", Status = "Active" };
                var d17 = new Donor { OrgID = hope.OrgID, DonorType = "Individual", DonorName = "Engr. Patricia Domingo", ContactNo = "0922-415-7730", Email = "p.domingo@design.ph", Address = "Toril, Davao City", Status = "Active" };
                db.Donors.AddRange(d12, d13, d14, d15, d16, d17);
                db.SaveChanges();

                // Add 2 Active Programs + 1 Closed Historical Program
                var liveli = new Models.Program
                {
                    OrgID = hope.OrgID, ProgramCode = "LIVELI-06", ProgramName = "Livelihood & Skills Hub",
                    Description = "Vocational toolkits, sewing cooperatives, and micro-enterprise training",
                    StartDate = DateTime.Today.AddMonths(-5), Status = "Active"
                };
                var edutech = new Models.Program
                {
                    OrgID = hope.OrgID, ProgramCode = "EDUTECH-07", ProgramName = "Digital Learning Classrooms",
                    Description = "Refurbished laptops, offline learning hubs, and teacher ICT workshops",
                    StartDate = DateTime.Today.AddMonths(-4), Status = "Active"
                };
                var closedMed = new Models.Program
                {
                    OrgID = hope.OrgID, ProgramCode = "MED-00", ProgramName = $"{yr - 1} Barangay Dengue Drive",
                    Description = "Completed prior-year community fogging and larvicide campaign (₱0.00 balance)",
                    StartDate = new DateTime(yr - 1, 4, 1), EndDate = new DateTime(yr - 1, 8, 30), Status = "Closed"
                };
                db.Programs.AddRange(liveli, edutech, closedMed);
                db.SaveChanges();

                int byAdmin = hopeAdmin?.UserID ?? hopeFin.UserID;
                db.ProgramCoordinators.AddRange(
                    new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = liveli.ProgramID, UserID = coord2.UserID, AssignedBy = byAdmin, DateAssigned = DateTime.Today.AddMonths(-5), Status = "Active" },
                    new ProgramCoordinator { OrgID = hope.OrgID, ProgramID = edutech.ProgramID, UserID = coord1.UserID, AssignedBy = byAdmin, DateAssigned = DateTime.Today.AddMonths(-4), Status = "Active" }
                );

                // Closed Historical Campaign MED-00 (balanced cleanly to ₱0.00)
                var histDnMed = new Donation
                {
                    OrgID = hope.OrgID, ReferenceNo = $"DN-{yr - 1}-0098", DonorID = d13.DonorID, RecordedBy = hopeFin.UserID,
                    Amount = 60_000.00m, DonationDate = new DateTime(yr - 1, 4, 5), Classification = "Restricted",
                    DesignatedProgramID = closedMed.ProgramID, Status = "Recorded", Remarks = "Prior-year community dengue grant"
                };
                db.Donations.Add(histDnMed);
                db.SaveChanges();
                db.FundAllocations.Add(new FundAllocation
                {
                    OrgID = hope.OrgID, DonationID = histDnMed.DonationID, ProgramID = closedMed.ProgramID, AllocatedBy = hopeFin.UserID,
                    AllocatedAmount = 60_000.00m, AllocationDate = histDnMed.DonationDate, AllocationType = "Auto", Status = "Active"
                });
                var histReqMed = new ExpenseRequest
                {
                    OrgID = hope.OrgID, RequestNo = $"ER-{yr - 1}-0098", ProgramID = closedMed.ProgramID, CategoryID = catMed,
                    RequestedBy = coord1.UserID, Amount = 60_000.00m, Purpose = "Misting equipment and medical preventive kits",
                    DateRequested = new DateTime(yr - 1, 5, 10), RequiredApprovals = 1, Status = "Disbursed"
                };
                db.ExpenseRequests.Add(histReqMed);
                db.SaveChanges();
                db.ExpenseApprovals.Add(new ExpenseApproval
                {
                    OrgID = hope.OrgID, RequestID = histReqMed.RequestID, ApproverID = app1.UserID, StepNo = 1,
                    Decision = "Approved", DecisionDate = new DateTime(yr - 1, 5, 12), Remarks = "Approved prior-year health drive"
                });
                db.Disbursements.Add(new Disbursement
                {
                    OrgID = hope.OrgID, RequestID = histReqMed.RequestID, ReleasedBy = hopeFin.UserID, Amount = 60_000.00m,
                    DisbursementDate = new DateTime(yr - 1, 5, 15), VoucherNo = $"CV-{yr - 1}-0098", Remarks = "Full prior-year health disbursement"
                });

                // 14 Multi-Month Cash Donations across Months -5 .. Current Month
                var dn21 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0021", DonorID = d12.DonorID, RecordedBy = hopeFin.UserID, Amount = 180_000.00m, DonationDate = DateTime.Today.AddMonths(-5), Classification = "Restricted", DesignatedProgramID = liveli.ProgramID, Status = "Recorded", Remarks = "Livelihood skills center launch grant" };
                var dn22 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0022", DonorID = d13.DonorID, RecordedBy = hopeFin.UserID, Amount = 120_000.00m, DonationDate = DateTime.Today.AddMonths(-4), Classification = "General", Status = "Recorded", Remarks = "Multi-program community development reserve" };
                var dn27 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0027", DonorID = d14.DonorID, RecordedBy = hopeFin.UserID, Amount = 125_000.00m, DonationDate = DateTime.Today.AddMonths(-4).AddDays(4), Classification = "Restricted", DesignatedProgramID = (scholar ?? liveli).ProgramID, Status = "Recorded", Remarks = "University & senior-high scholar fund" };
                var dn23 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0023", DonorID = d14.DonorID, RecordedBy = hopeFin.UserID, Amount = 210_000.00m, DonationDate = DateTime.Today.AddMonths(-3), Classification = "Restricted", DesignatedProgramID = edutech.ProgramID, Status = "Recorded", Remarks = "ICT learning hub workstation sponsorship" };
                var dn25 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0025", DonorID = d15.DonorID, RecordedBy = hopeFin.UserID, Amount = 95_000.00m, DonationDate = DateTime.Today.AddMonths(-3).AddDays(6), Classification = "General", Status = "Recorded", Remarks = "Education & community nutrition pool" };
                var dn32 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0032", DonorID = d16.DonorID, RecordedBy = hopeFin.UserID, Amount = 65_000.00m, DonationDate = DateTime.Today.AddDays(-92), Classification = "General", Status = "Recorded", Remarks = "Early quarter partner pledge" };
                var dn24 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0024", DonorID = d12.DonorID, RecordedBy = hopeFin.UserID, Amount = 110_000.00m, DonationDate = DateTime.Today.AddMonths(-2), Classification = "Restricted", DesignatedProgramID = (water ?? edutech).ProgramID, Status = "Recorded", Remarks = "Barangay water tank expansion tranche" };
                var dn26 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0026", DonorID = d13.DonorID, RecordedBy = hopeFin.UserID, Amount = 135_000.00m, DonationDate = DateTime.Today.AddMonths(-2).AddDays(5), Classification = "Restricted", DesignatedProgramID = (feeding ?? liveli).ProgramID, Status = "Recorded", Remarks = "Daily school nutrition extension" };
                var dn31 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0031", DonorID = d17.DonorID, RecordedBy = hopeFin.UserID, Amount = 45_000.00m, DonationDate = DateTime.Today.AddDays(-75), Classification = "General", Status = "Recorded", Remarks = "Individual unrestricted gift" };
                var dn28 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0028", DonorID = d13.DonorID, RecordedBy = hopeFin.UserID, Amount = 85_000.00m, DonationDate = DateTime.Today.AddMonths(-1), Classification = "General", Status = "Recorded", Remarks = "Unrestricted operations reinforcement" };
                var dn29 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0029", DonorID = d15.DonorID, RecordedBy = hopeFin.UserID, Amount = 90_000.00m, DonationDate = DateTime.Today.AddMonths(-1).AddDays(3), Classification = "General", Status = "Recorded", Remarks = "Rapid relief readiness reserve" };
                var dn30 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0030", DonorID = d12.DonorID, RecordedBy = hopeFin.UserID, Amount = 150_000.00m, DonationDate = DateTime.Today.AddMonths(-1).AddDays(7), Classification = "Restricted", DesignatedProgramID = (feeding ?? liveli).ProgramID, Status = "Recorded", Remarks = "Community kitchen expansion grant" };
                var dn33 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0033", DonorID = d14.DonorID, RecordedBy = hopeFin.UserID, Amount = 70_000.00m, DonationDate = DateTime.Today.AddDays(-3), Classification = "General", Status = "Recorded", Remarks = "Current month unrestricted fund" };
                var dn34 = new Donation { OrgID = hope.OrgID, ReferenceNo = $"DN-{yr}-0034", DonorID = d15.DonorID, RecordedBy = hopeFin.UserID, Amount = 25_000.00m, DonationDate = DateTime.Today.AddDays(-2), Classification = "General", Status = "Voided", VoidReason = "Donor requested bank transfer adjustment prior to clearing" };
                db.Donations.AddRange(dn21, dn22, dn27, dn23, dn25, dn32, dn24, dn26, dn31, dn28, dn29, dn30, dn33, dn34);
                db.SaveChanges();

                // Active Auto + Manual + 1 Reversed Allocation
                db.FundAllocations.AddRange(
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn21.DonationID, ProgramID = liveli.ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 180_000.00m, AllocationDate = dn21.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn22.DonationID, ProgramID = liveli.ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 75_000.00m, AllocationDate = dn22.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn22.DonationID, ProgramID = edutech.ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 20_000.00m, AllocationDate = dn22.DonationDate.AddDays(1), AllocationType = "Manual", Status = "Reversed", ReverseReason = "Moved to digital classroom dedicated grant" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn27.DonationID, ProgramID = (scholar ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 125_000.00m, AllocationDate = dn27.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn23.DonationID, ProgramID = edutech.ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 210_000.00m, AllocationDate = dn23.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn25.DonationID, ProgramID = edutech.ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 55_000.00m, AllocationDate = dn25.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn25.DonationID, ProgramID = (feeding ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 40_000.00m, AllocationDate = dn25.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn24.DonationID, ProgramID = (water ?? edutech).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 110_000.00m, AllocationDate = dn24.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn26.DonationID, ProgramID = (feeding ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 135_000.00m, AllocationDate = dn26.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn28.DonationID, ProgramID = (water ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 45_000.00m, AllocationDate = dn28.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn29.DonationID, ProgramID = (relief ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 40_000.00m, AllocationDate = dn29.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn30.DonationID, ProgramID = (feeding ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 150_000.00m, AllocationDate = dn30.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = hope.OrgID, DonationID = dn33.DonationID, ProgramID = (scholar ?? liveli).ProgramID, AllocatedBy = hopeFin.UserID, AllocatedAmount = 30_000.00m, AllocationDate = dn33.DonationDate, AllocationType = "Manual", Status = "Active" }
                );
                db.SaveChanges();

                // 12 Expense Requests across Disbursed / Approved / Partially Approved / Overdue / Pending
                int waterPid = (water ?? edutech).ProgramID;
                int feedPid = (feeding ?? liveli).ProgramID;

                var er21 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0021", ProgramID = liveli.ProgramID, CategoryID = catSup, RequestedBy = coord2.UserID, Amount = 65_000.00m, Purpose = "Industrial sewing machines and starter textile rolls for women coop", DateRequested = DateTime.Today.AddDays(-50), RequiredApprovals = 2, Status = "Disbursed" };
                var er22 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0022", ProgramID = liveli.ProgramID, CategoryID = catHon, RequestedBy = coord2.UserID, Amount = 28_000.00m, Purpose = "TESDA skills trainer honoraria across 4 weekend cohorts", DateRequested = DateTime.Today.AddDays(-35), RequiredApprovals = 1, Status = "Disbursed" };
                var er23 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0023", ProgramID = liveli.ProgramID, CategoryID = catVen, RequestedBy = coord2.UserID, Amount = 24_000.00m, Purpose = "Barangay livelihood trade fair booth setup and sound system", DateRequested = DateTime.Today.AddDays(-8), RequiredApprovals = 1, Status = "Approved" };
                var er24 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0024", ProgramID = liveli.ProgramID, CategoryID = catSup, RequestedBy = coord2.UserID, Amount = 68_000.00m, Purpose = "Bakery ovens and baking startup packages for 15 families", DateRequested = DateTime.Today.AddDays(-3), RequiredApprovals = 2, Status = "Partially Approved" };

                var er25 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0025", ProgramID = edutech.ProgramID, CategoryID = catSup, RequestedBy = coord1.UserID, Amount = 82_000.00m, Purpose = "12 desktop learning terminals and offline solar router hubs", DateRequested = DateTime.Today.AddDays(-44), RequiredApprovals = 2, Status = "Disbursed" };
                var er26 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0026", ProgramID = edutech.ProgramID, CategoryID = catTrn, RequestedBy = coord1.UserID, Amount = 35_000.00m, Purpose = "Inter-barangay delivery van hire and technician field travel", DateRequested = DateTime.Today.AddDays(-24), RequiredApprovals = 1, Status = "Disbursed" };
                var er27 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0027", ProgramID = edutech.ProgramID, CategoryID = catSup, RequestedBy = coord1.UserID, Amount = 72_000.00m, Purpose = "Classroom projectors, UPS battery backups, and Surge units", DateRequested = DateTime.Today.AddDays(-2), RequiredApprovals = 2, Status = "Partially Approved" };
                var er28 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0028", ProgramID = edutech.ProgramID, CategoryID = catHon, RequestedBy = coord1.UserID, Amount = 14_500.00m, Purpose = "Weekend teacher ICT literacy facilitators stipends", DateRequested = DateTime.Today.AddDays(-6), RequiredApprovals = 1, Status = "Pending" };

                var er29 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0029", ProgramID = waterPid, CategoryID = catSup, RequestedBy = coord2.UserID, Amount = 42_000.00m, Purpose = "PVC pipeline manifolds and UV sterilizer cartridges", DateRequested = DateTime.Today.AddDays(-28), RequiredApprovals = 1, Status = "Disbursed" };
                var er30 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0030", ProgramID = waterPid, CategoryID = catTrn, RequestedBy = coord2.UserID, Amount = 19_000.00m, Purpose = "Hauling truck charter for upland spring tank installation", DateRequested = DateTime.Today.AddDays(-5), RequiredApprovals = 1, Status = "Approved" };
                var er31 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0031", ProgramID = feedPid, CategoryID = catFood, RequestedBy = coord1.UserID, Amount = 75_000.00m, Purpose = "Monthly fortified grain, milk, and fresh produce procurement", DateRequested = DateTime.Today.AddDays(-21), RequiredApprovals = 2, Status = "Disbursed" };
                var er32 = new ExpenseRequest { OrgID = hope.OrgID, RequestNo = $"ER-{yr}-0032", ProgramID = feedPid, CategoryID = catTrn, RequestedBy = coord1.UserID, Amount = 16_000.00m, Purpose = "Insulated food transport crates and morning route fuel", DateRequested = DateTime.Today.AddDays(-1), RequiredApprovals = 1, Status = "Pending" };

                db.ExpenseRequests.AddRange(er21, er22, er23, er24, er25, er26, er27, er28, er29, er30, er31, er32);
                db.SaveChanges();

                db.ExpenseApprovals.AddRange(
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er21.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-49), Remarks = "Verified 3 supplier quotes." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er21.RequestID, ApproverID = app2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-48), Remarks = "Final approval granted for livelihood equipment." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er22.RequestID, ApproverID = app2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-34), Remarks = "Trainer schedule verified." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er23.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-7), Remarks = "Cleared for disbursement." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er24.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-2), Remarks = "Step 1 signed; awaiting co-signer." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er25.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-43), Remarks = "Hardware specification cleared." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er25.RequestID, ApproverID = app2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-42), Remarks = "Step 2 dual approval completed." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er26.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-23), Remarks = "Dispatch route verified." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er27.RequestID, ApproverID = app2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-1), Remarks = "Step 1 signed; awaiting 2nd Approving Officer." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er29.RequestID, ApproverID = app2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-27), Remarks = "Approved filtration components." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er30.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-4), Remarks = "Approved upland delivery transport." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er31.RequestID, ApproverID = app1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-20), Remarks = "Verified nutrition supplier pricing." },
                    new ExpenseApproval { OrgID = hope.OrgID, RequestID = er31.RequestID, ApproverID = app2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-19), Remarks = "Final approval signed." }
                );

                db.Disbursements.AddRange(
                    new Disbursement { OrgID = hope.OrgID, RequestID = er21.RequestID, ReleasedBy = hopeFin.UserID, Amount = 65_000.00m, DisbursementDate = DateTime.Today.AddDays(-47), VoucherNo = $"CV-{yr}-0021", Remarks = "Check released to sewing supplier" },
                    new Disbursement { OrgID = hope.OrgID, RequestID = er22.RequestID, ReleasedBy = hopeFin.UserID, Amount = 28_000.00m, DisbursementDate = DateTime.Today.AddDays(-33), VoucherNo = $"CV-{yr}-0022", Remarks = "Trainer payroll voucher signed" },
                    new Disbursement { OrgID = hope.OrgID, RequestID = er25.RequestID, ReleasedBy = hopeFin.UserID, Amount = 82_000.00m, DisbursementDate = DateTime.Today.AddDays(-41), VoucherNo = $"CV-{yr}-0023", Remarks = "Paid ICT equipment invoice" },
                    new Disbursement { OrgID = hope.OrgID, RequestID = er26.RequestID, ReleasedBy = hopeFin.UserID, Amount = 35_000.00m, DisbursementDate = DateTime.Today.AddDays(-22), VoucherNo = $"CV-{yr}-0024", Remarks = "Field van rental released" },
                    new Disbursement { OrgID = hope.OrgID, RequestID = er29.RequestID, ReleasedBy = hopeFin.UserID, Amount = 42_000.00m, DisbursementDate = DateTime.Today.AddDays(-26), VoucherNo = $"CV-{yr}-0025", Remarks = "Filtration supplier paid" },
                    new Disbursement { OrgID = hope.OrgID, RequestID = er31.RequestID, ReleasedBy = hopeFin.UserID, Amount = 75_000.00m, DisbursementDate = DateTime.Today.AddDays(-18), VoucherNo = $"CV-{yr}-0026", Remarks = "Released nutrition bulk order" }
                );

                // 7-Day Activity Audit Trail across Days -6 .. Today
                var auditSeeds = new (int DayOffset, int Hour, int? Org, int User, string Action, string Table, string Details)[]
                {
                    (6, 9, hope.OrgID, hopeFin.UserID, "Create", "Donations", "Recorded monthly feeding donation batch"),
                    (6, 11, hope.OrgID, coord1.UserID, "Submit", "ExpenseRequests", $"Submitted ER-{yr}-0028 for teacher ICT stipends"),
                    (6, 15, null, superAdmin?.UserID ?? byAdmin, "Sync", "Organizations", "Reviewed partner NGO sync health across cloud server"),
                    (5, 10, hope.OrgID, coord2.UserID, "Submit", "ExpenseRequests", $"Submitted ER-{yr}-0030 for spring tank hauling"),
                    (5, 14, hope.OrgID, hopeFin.UserID, "Allocate", "FundAllocations", "Allocated General reserves to WATER-05"),
                    (5, 16, hope.OrgID, hopeAdmin?.UserID ?? byAdmin, "Update", "Users", "Verified active coordinator assignments"),
                    (4, 9, hope.OrgID, app1.UserID, "Approve", "ExpenseRequests", $"Approved ER-{yr}-0030 at Step 1/1 -> Approved"),
                    (4, 13, hope.OrgID, hopeFin.UserID, "Export", "Reports", "Exported monthly program balances PDF"),
                    (3, 10, hope.OrgID, hopeFin.UserID, "Create", "Donations", $"Recorded DN-{yr}-0033 (₱70,000.00)"),
                    (3, 14, hope.OrgID, coord2.UserID, "Submit", "ExpenseRequests", $"Submitted ER-{yr}-0024 for bakery startup kits"),
                    (3, 17, null, superAdmin?.UserID ?? byAdmin, "Backup", "Database", "Verified platform database backup integrity"),
                    (2, 9, hope.OrgID, app1.UserID, "Approve", "ExpenseRequests", $"Approved ER-{yr}-0024 (Step 1 of 2)"),
                    (2, 11, hope.OrgID, hopeFin.UserID, "Void", "Donations", $"Voided DN-{yr}-0034 pending transfer correction"),
                    (2, 16, hope.OrgID, coord1.UserID, "Submit", "ExpenseRequests", $"Submitted ER-{yr}-0027 for classroom projectors"),
                    (1, 10, hope.OrgID, app2.UserID, "Approve", "ExpenseRequests", $"Approved ER-{yr}-0027 (Step 1 of 2)"),
                    (1, 14, hope.OrgID, coord1.UserID, "Submit", "ExpenseRequests", $"Submitted ER-{yr}-0032 for feeding transport"),
                    (1, 16, hope.OrgID, hopeFin.UserID, "Allocate", "FundAllocations", "Allocated ₱30,000.00 to SCHOL-02"),
                    (0, 8, hope.OrgID, hopeAdmin?.UserID ?? byAdmin, "Login", "Users", "Signed in to review approval queue"),
                    (0, 9, null, superAdmin?.UserID ?? byAdmin, "Update", "Organizations", "Refreshed live multi-NGO portfolio metrics")
                };
                foreach (var a in auditSeeds)
                {
                    db.AuditLogs.Add(new AuditLog
                    {
                        OrgID = a.Org,
                        UserID = a.User,
                        Action = a.Action,
                        TableName = a.Table,
                        Details = a.Details,
                        LogDate = DateTime.Today.AddDays(-a.DayOffset).AddHours(a.Hour)
                    });
                }
                db.SaveChanges();
            }
        }

        // 2. Green Earth Relief PH expansion (+AGRI-04, +donors, +multi-month donations & requests)
        var green = db.Organizations.FirstOrDefault(o => o.OrgName == "Green Earth Relief PH");
        if (green != null && !db.Programs.Any(p => p.OrgID == green.OrgID && p.ProgramCode == "AGRI-04"))
        {
            var gAdmin = db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.RoleID == Roles.Administrator);
            var gFin = db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.RoleID == Roles.FinanceOfficer);
            var gApp1 = db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.UserName == "approver.green")
                ?? db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.RoleID == Roles.ApprovingOfficer);
            var gApp2 = db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.UserName == "approver2.green") ?? gApp1;
            var gCoord = db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.UserName == "coord.green")
                ?? db.Users.FirstOrDefault(u => u.OrgID == green.OrgID && u.RoleID == Roles.ProgramCoordinator);
            var coast = db.Programs.FirstOrDefault(p => p.OrgID == green.OrgID && p.ProgramCode == "COAST-02");
            var solar = db.Programs.FirstOrDefault(p => p.OrgID == green.OrgID && p.ProgramCode == "SOLAR-03");
            var gCats = db.ExpenseCategories.Where(c => c.OrgID == green.OrgID && c.Status == "Active").ToList();

            if (gFin != null && gApp1 != null && gApp2 != null && gCoord != null && gCats.Count > 0)
            {
                int gSup = (gCats.FirstOrDefault(c => c.CategoryName == "Supplies") ?? gCats[0]).CategoryID;
                int gTrn = (gCats.FirstOrDefault(c => c.CategoryName == "Transportation") ?? gCats[0]).CategoryID;

                var gd5 = new Donor { OrgID = green.OrgID, DonorType = "Organization", DonorName = "Mindanao Agri-Coop Trust", ContactNo = "(082) 305-8840", Email = "fund@agri-trust.ph", Address = "Matina, Davao City", Status = "Active" };
                var gd6 = new Donor { OrgID = green.OrgID, DonorType = "Individual", DonorName = "Atty. Carlo Dizon", ContactNo = "0917-412-9901", Email = "cdizon@greenlaw.ph", Address = "Buhangin, Davao City", Status = "Active" };
                db.Donors.AddRange(gd5, gd6);
                db.SaveChanges();

                var agri = new Models.Program
                {
                    OrgID = green.OrgID, ProgramCode = "AGRI-04", ProgramName = "Sustainable Agroforestry",
                    Description = "Fruit tree intercropping, composting pits, and smallholder farming tools",
                    StartDate = DateTime.Today.AddMonths(-4), Status = "Active"
                };
                db.Programs.Add(agri);
                db.SaveChanges();
                db.ProgramCoordinators.Add(new ProgramCoordinator
                {
                    OrgID = green.OrgID, ProgramID = agri.ProgramID, UserID = gCoord.UserID,
                    AssignedBy = gAdmin?.UserID ?? gFin.UserID, DateAssigned = DateTime.Today.AddMonths(-4), Status = "Active"
                });

                var gdn21 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0021", DonorID = gd5.DonorID, RecordedBy = gFin.UserID, Amount = 140_000.00m, DonationDate = DateTime.Today.AddMonths(-4), Classification = "Restricted", DesignatedProgramID = agri.ProgramID, Status = "Recorded", Remarks = "Agroforestry starter tools and cacao seedlings" };
                var gdn22 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0022", DonorID = gd6.DonorID, RecordedBy = gFin.UserID, Amount = 60_000.00m, DonationDate = DateTime.Today.AddMonths(-3), Classification = "General", Status = "Recorded", Remarks = "Environmental resilience reserve" };
                var gdn23 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0023", DonorID = gd5.DonorID, RecordedBy = gFin.UserID, Amount = 80_000.00m, DonationDate = DateTime.Today.AddMonths(-2), Classification = "Restricted", DesignatedProgramID = (solar ?? agri).ProgramID, Status = "Recorded", Remarks = "Phase 2 solar micro-grid grant" };
                var gdn24 = new Donation { OrgID = green.OrgID, ReferenceNo = $"DN-{yr}-0024", DonorID = gd6.DonorID, RecordedBy = gFin.UserID, Amount = 45_000.00m, DonationDate = DateTime.Today.AddMonths(-1), Classification = "General", Status = "Recorded", Remarks = "Community cleanup general support" };
                db.Donations.AddRange(gdn21, gdn22, gdn23, gdn24);
                db.SaveChanges();

                db.FundAllocations.AddRange(
                    new FundAllocation { OrgID = green.OrgID, DonationID = gdn21.DonationID, ProgramID = agri.ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 140_000.00m, AllocationDate = gdn21.DonationDate, AllocationType = "Auto", Status = "Active" },
                    new FundAllocation { OrgID = green.OrgID, DonationID = gdn22.DonationID, ProgramID = (coast ?? agri).ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 25_000.00m, AllocationDate = gdn22.DonationDate, AllocationType = "Manual", Status = "Active" },
                    new FundAllocation { OrgID = green.OrgID, DonationID = gdn23.DonationID, ProgramID = (solar ?? agri).ProgramID, AllocatedBy = gFin.UserID, AllocatedAmount = 80_000.00m, AllocationDate = gdn23.DonationDate, AllocationType = "Auto", Status = "Active" }
                );

                var ger21 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0021", ProgramID = agri.ProgramID, CategoryID = gSup, RequestedBy = gCoord.UserID, Amount = 38_000.00m, Purpose = "Grafted cacao seedlings, vermicast bins, and shovels", DateRequested = DateTime.Today.AddDays(-25), RequiredApprovals = 2, Status = "Disbursed" };
                var ger22 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0022", ProgramID = agri.ProgramID, CategoryID = gTrn, RequestedBy = gCoord.UserID, Amount = 18_500.00m, Purpose = "Pickup rental for farm demo delivery", DateRequested = DateTime.Today.AddDays(-4), RequiredApprovals = 1, Status = "Approved" };
                var ger23 = new ExpenseRequest { OrgID = green.OrgID, RequestNo = $"ER-{yr}-0023", ProgramID = (solar ?? agri).ProgramID, CategoryID = gSup, RequestedBy = gCoord.UserID, Amount = 31_000.00m, Purpose = "Solar charge controllers and waterproof cabling", DateRequested = DateTime.Today.AddDays(-2), RequiredApprovals = 2, Status = "Partially Approved" };
                db.ExpenseRequests.AddRange(ger21, ger22, ger23);
                db.SaveChanges();

                db.ExpenseApprovals.AddRange(
                    new ExpenseApproval { OrgID = green.OrgID, RequestID = ger21.RequestID, ApproverID = gApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-24), Remarks = "Seedling supplier vetted" },
                    new ExpenseApproval { OrgID = green.OrgID, RequestID = ger21.RequestID, ApproverID = gApp2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-23), Remarks = "Final approval granted" },
                    new ExpenseApproval { OrgID = green.OrgID, RequestID = ger22.RequestID, ApproverID = gApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-3), Remarks = "Approved dispatch transport" },
                    new ExpenseApproval { OrgID = green.OrgID, RequestID = ger23.RequestID, ApproverID = gApp2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-1), Remarks = "Step 1 verified hardware spec" }
                );
                db.Disbursements.Add(new Disbursement
                {
                    OrgID = green.OrgID, RequestID = ger21.RequestID, ReleasedBy = gFin.UserID, Amount = 38_000.00m,
                    DisbursementDate = DateTime.Today.AddDays(-22), VoucherNo = $"CV-{yr}-0021", Remarks = "Paid agroforestry seedling order"
                });
                db.AuditLogs.Add(new AuditLog
                {
                    OrgID = green.OrgID, UserID = gFin.UserID, Action = "Create", TableName = "Programs",
                    Details = "Expanded Green Earth Relief PH with AGRI-04 multi-month portfolio", LogDate = DateTime.Today.AddDays(-1).AddHours(11)
                });
                db.SaveChanges();
            }
        }

        // 3. 4th Partner NGO: Visayas Coastal Care Foundation (Active, full multi-role workflow)
        if (!db.Organizations.Any(o => o.OrgName == "Visayas Coastal Care Foundation"))
        {
            var visayas = new Organization
            {
                OrgName = "Visayas Coastal Care Foundation",
                Address = "88 Osmena Blvd, Cebu City",
                ContactNo = "(032) 418-6620",
                ApprovalThreshold = 40_000.00m,
                Status = "Active"
            };
            db.Organizations.Add(visayas);
            db.SaveChanges();

            var vAnon = new Donor { OrgID = visayas.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" };
            var vd1 = new Donor { OrgID = visayas.OrgID, DonorType = "Organization", DonorName = "Cebu Maritime Alliance", ContactNo = "(032) 231-5500", Email = "grants@cebumaritime.ph", Address = "North Reclamation, Cebu City", Status = "Active" };
            var vd2 = new Donor { OrgID = visayas.OrgID, DonorType = "Individual", DonorName = "Capt. Rafael Villareal", ContactNo = "0917-318-9940", Email = "rvillareal@sea.ph", Address = "Lapu-Lapu City", Status = "Active" };
            var vd3 = new Donor { OrgID = visayas.OrgID, DonorType = "Organization", DonorName = "Visayas Power & Light CSR", ContactNo = "(032) 230-8300", Email = "csr@visayaspower.ph", Address = "Cebu Business Park, Cebu City", Status = "Active" };
            var vd4 = new Donor { OrgID = visayas.OrgID, DonorType = "Individual", DonorName = "Dra. Marisol Abad", ContactNo = "0919-620-3388", Email = "marisol.abad@clinic.ph", Address = "Mandaue City", Status = "Active" };
            db.Donors.AddRange(vAnon, vd1, vd2, vd3, vd4);

            var vCats = OrgService.DefaultCategories.Select(c => new ExpenseCategory { OrgID = visayas.OrgID, CategoryName = c, Status = "Active" }).ToList();
            db.ExpenseCategories.AddRange(vCats);

            var vAdmin = new User { OrgID = visayas.OrgID, RoleID = Roles.Administrator, FullName = "Armando Navarro", UserName = "admin.visayas", PasswordHash = pwHash, Status = "Active" };
            var vFin = new User { OrgID = visayas.OrgID, RoleID = Roles.FinanceOfficer, FullName = "Camille Soriano", UserName = "finance.visayas", PasswordHash = pwHash, Status = "Active" };
            var vApp1 = new User { OrgID = visayas.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Atty. Gabriel Salgado", UserName = "approver.visayas", PasswordHash = pwHash, Status = "Active" };
            var vApp2 = new User { OrgID = visayas.OrgID, RoleID = Roles.ApprovingOfficer, FullName = "Dr. Celine Yu", UserName = "approver2.visayas", PasswordHash = pwHash, Status = "Active" };
            var vCoord = new User { OrgID = visayas.OrgID, RoleID = Roles.ProgramCoordinator, FullName = "Jericho Mercado", UserName = "coord.visayas", PasswordHash = pwHash, Status = "Active" };
            db.Users.AddRange(vAdmin, vFin, vApp1, vApp2, vCoord);
            db.SaveChanges();

            var vp1 = new Models.Program { OrgID = visayas.OrgID, ProgramCode = "FISHER-01", ProgramName = "Fisherfolk Boat Repair", Description = "Fiberglass hull repair kits and marine safety gear for coastal families", StartDate = DateTime.Today.AddMonths(-4), Status = "Active" };
            var vp2 = new Models.Program { OrgID = visayas.OrgID, ProgramCode = "SHELTER-02", ProgramName = "Coastal Shelter Resilience", Description = "Roof tie-downs and storm-resistant housing repair materials", StartDate = DateTime.Today.AddMonths(-3), Status = "Active" };
            var vp3 = new Models.Program { OrgID = visayas.OrgID, ProgramCode = "CLINIC-03", ProgramName = "Island Health Boats", Description = "Bi-weekly mobile clinic sea missions across island barangays", StartDate = DateTime.Today.AddMonths(-2), Status = "Active" };
            db.Programs.AddRange(vp1, vp2, vp3);
            db.SaveChanges();

            db.ProgramCoordinators.AddRange(
                new ProgramCoordinator { OrgID = visayas.OrgID, ProgramID = vp1.ProgramID, UserID = vCoord.UserID, AssignedBy = vAdmin.UserID, DateAssigned = DateTime.Today.AddMonths(-4), Status = "Active" },
                new ProgramCoordinator { OrgID = visayas.OrgID, ProgramID = vp2.ProgramID, UserID = vCoord.UserID, AssignedBy = vAdmin.UserID, DateAssigned = DateTime.Today.AddMonths(-3), Status = "Active" },
                new ProgramCoordinator { OrgID = visayas.OrgID, ProgramID = vp3.ProgramID, UserID = vCoord.UserID, AssignedBy = vAdmin.UserID, DateAssigned = DateTime.Today.AddMonths(-2), Status = "Active" }
            );

            var vdn1 = new Donation { OrgID = visayas.OrgID, ReferenceNo = $"DN-{yr}-0001", DonorID = vd1.DonorID, RecordedBy = vFin.UserID, Amount = 160_000.00m, DonationDate = DateTime.Today.AddMonths(-4), Classification = "Restricted", DesignatedProgramID = vp1.ProgramID, Status = "Recorded", Remarks = "Fisherfolk marine fleet recovery fund" };
            var vdn2 = new Donation { OrgID = visayas.OrgID, ReferenceNo = $"DN-{yr}-0002", DonorID = vd2.DonorID, RecordedBy = vFin.UserID, Amount = 75_000.00m, DonationDate = DateTime.Today.AddMonths(-3), Classification = "General", Status = "Recorded", Remarks = "Flexible Visayas coastal emergency pool" };
            var vdn3 = new Donation { OrgID = visayas.OrgID, ReferenceNo = $"DN-{yr}-0003", DonorID = vd3.DonorID, RecordedBy = vFin.UserID, Amount = 140_000.00m, DonationDate = DateTime.Today.AddMonths(-2), Classification = "Restricted", DesignatedProgramID = vp2.ProgramID, Status = "Recorded", Remarks = "Storm roof retrofit partnership" };
            var vdn4 = new Donation { OrgID = visayas.OrgID, ReferenceNo = $"DN-{yr}-0004", DonorID = vd4.DonorID, RecordedBy = vFin.UserID, Amount = 110_000.00m, DonationDate = DateTime.Today.AddMonths(-1), Classification = "Restricted", DesignatedProgramID = vp3.ProgramID, Status = "Recorded", Remarks = "Island medical boat support grant" };
            var vdn5 = new Donation { OrgID = visayas.OrgID, ReferenceNo = $"DN-{yr}-0005", DonorID = vAnon.DonorID, RecordedBy = vFin.UserID, Amount = 35_000.00m, DonationDate = DateTime.Today.AddDays(-4), Classification = "General", Status = "Recorded", Remarks = "Community port donation drive" };
            db.Donations.AddRange(vdn1, vdn2, vdn3, vdn4, vdn5);
            db.SaveChanges();

            db.FundAllocations.AddRange(
                new FundAllocation { OrgID = visayas.OrgID, DonationID = vdn1.DonationID, ProgramID = vp1.ProgramID, AllocatedBy = vFin.UserID, AllocatedAmount = 160_000.00m, AllocationDate = vdn1.DonationDate, AllocationType = "Auto", Status = "Active" },
                new FundAllocation { OrgID = visayas.OrgID, DonationID = vdn2.DonationID, ProgramID = vp1.ProgramID, AllocatedBy = vFin.UserID, AllocatedAmount = 30_000.00m, AllocationDate = vdn2.DonationDate, AllocationType = "Manual", Status = "Active" },
                new FundAllocation { OrgID = visayas.OrgID, DonationID = vdn2.DonationID, ProgramID = vp2.ProgramID, AllocatedBy = vFin.UserID, AllocatedAmount = 25_000.00m, AllocationDate = vdn2.DonationDate, AllocationType = "Manual", Status = "Active" },
                new FundAllocation { OrgID = visayas.OrgID, DonationID = vdn3.DonationID, ProgramID = vp2.ProgramID, AllocatedBy = vFin.UserID, AllocatedAmount = 140_000.00m, AllocationDate = vdn3.DonationDate, AllocationType = "Auto", Status = "Active" },
                new FundAllocation { OrgID = visayas.OrgID, DonationID = vdn4.DonationID, ProgramID = vp3.ProgramID, AllocatedBy = vFin.UserID, AllocatedAmount = 110_000.00m, AllocationDate = vdn4.DonationDate, AllocationType = "Auto", Status = "Active" }
            );

            int vSup = (vCats.FirstOrDefault(c => c.CategoryName == "Supplies") ?? vCats[0]).CategoryID;
            int vTrn = (vCats.FirstOrDefault(c => c.CategoryName == "Transportation") ?? vCats[0]).CategoryID;

            var ver1 = new ExpenseRequest { OrgID = visayas.OrgID, RequestNo = $"ER-{yr}-0001", ProgramID = vp1.ProgramID, CategoryID = vSup, RequestedBy = vCoord.UserID, Amount = 52_000.00m, Purpose = "Marine epoxy resin, fiberglass sheets, and life vests for 20 boats", DateRequested = DateTime.Today.AddDays(-22), RequiredApprovals = 2, Status = "Disbursed" };
            var ver2 = new ExpenseRequest { OrgID = visayas.OrgID, RequestNo = $"ER-{yr}-0002", ProgramID = vp3.ProgramID, CategoryID = vTrn, RequestedBy = vCoord.UserID, Amount = 26_000.00m, Purpose = "Outrigger boat fuel and crew stipends for Bantayan Island mission", DateRequested = DateTime.Today.AddDays(-7), RequiredApprovals = 1, Status = "Approved" };
            var ver3 = new ExpenseRequest { OrgID = visayas.OrgID, RequestNo = $"ER-{yr}-0003", ProgramID = vp2.ProgramID, CategoryID = vSup, RequestedBy = vCoord.UserID, Amount = 48_000.00m, Purpose = "Galvanized roofing sheets and hurricane straps for coastal shelter", DateRequested = DateTime.Today.AddDays(-3), RequiredApprovals = 2, Status = "Partially Approved" };
            var ver4 = new ExpenseRequest { OrgID = visayas.OrgID, RequestNo = $"ER-{yr}-0004", ProgramID = vp3.ProgramID, CategoryID = vSup, RequestedBy = vCoord.UserID, Amount = 18_500.00m, Purpose = "Solar vaccine coolers and field diagnostic consumables", DateRequested = DateTime.Today.AddDays(-1), RequiredApprovals = 1, Status = "Pending" };
            db.ExpenseRequests.AddRange(ver1, ver2, ver3, ver4);
            db.SaveChanges();

            db.ExpenseApprovals.AddRange(
                new ExpenseApproval { OrgID = visayas.OrgID, RequestID = ver1.RequestID, ApproverID = vApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-21), Remarks = "Verified hardware quote" },
                new ExpenseApproval { OrgID = visayas.OrgID, RequestID = ver1.RequestID, ApproverID = vApp2.UserID, StepNo = 2, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-20), Remarks = "Final approval granted" },
                new ExpenseApproval { OrgID = visayas.OrgID, RequestID = ver2.RequestID, ApproverID = vApp1.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-6), Remarks = "Cleared island boat dispatch" },
                new ExpenseApproval { OrgID = visayas.OrgID, RequestID = ver3.RequestID, ApproverID = vApp2.UserID, StepNo = 1, Decision = "Approved", DecisionDate = DateTime.Now.AddDays(-2), Remarks = "Step 1 cleared; awaiting 2nd Approving Officer" }
            );
            db.Disbursements.Add(new Disbursement
            {
                OrgID = visayas.OrgID, RequestID = ver1.RequestID, ReleasedBy = vFin.UserID, Amount = 52_000.00m,
                DisbursementDate = DateTime.Today.AddDays(-19), VoucherNo = $"CV-{yr}-0001", Remarks = "Boat repair hardware invoice settled"
            });
            db.AuditLogs.Add(new AuditLog
            {
                OrgID = visayas.OrgID, UserID = vAdmin.UserID, Action = "Create", TableName = "Organizations",
                Details = "Onboarded Visayas Coastal Care Foundation with complete multi-role portfolio", LogDate = DateTime.Today.AddDays(-2).AddHours(10)
            });
            db.SaveChanges();
        }

        // Populate category descriptions when empty (idempotent)
        var catDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Supplies"] = "Field supplies, program kits, tools, and consumables",
            ["Food"] = "Nutrition packs, rice, meals, and clean drinking water",
            ["Transportation"] = "Fuel, delivery van/truck rentals, and boat charters",
            ["Honorarium"] = "Facilitator, trainer, tutor, and volunteer allowances",
            ["Utilities"] = "Electricity, water, internet, and hub communications",
            ["Venue and Logistics"] = "Outreach venues, tents, seating, and audio setup",
            ["Medical Supplies"] = "Medicines, health screening kits, and first-aid items"
        };
        bool catChanged = false;
        foreach (var c in db.ExpenseCategories.Where(c => c.Description == null || c.Description == "").ToList())
        {
            if (catDefaults.TryGetValue(c.CategoryName, out var desc))
            {
                c.Description = desc;
                catChanged = true;
            }
        }
        if (catChanged) db.SaveChanges();

        // Seed 1 Returned for Revision request on Hope Foundation so Returned workflow is testable immediately
        var hopeReturnedCheck = db.Organizations.FirstOrDefault(o => o.OrgName == "Hope Foundation");
        if (hopeReturnedCheck != null && !db.ExpenseRequests.Any(r => r.OrgID == hopeReturnedCheck.OrgID && r.RequestNo == $"ER-{yr}-0033"))
        {
            var edutech = db.Programs.FirstOrDefault(p => p.OrgID == hopeReturnedCheck.OrgID && p.ProgramCode == "EDUTECH-07");
            var coord1 = db.Users.FirstOrDefault(u => u.OrgID == hopeReturnedCheck.OrgID && u.UserName == "coordinator");
            var supCat = db.ExpenseCategories.FirstOrDefault(c => c.OrgID == hopeReturnedCheck.OrgID && c.CategoryName == "Supplies");
            if (edutech != null && coord1 != null && supCat != null)
            {
                db.ExpenseRequests.Add(new ExpenseRequest
                {
                    OrgID = hopeReturnedCheck.OrgID,
                    RequestNo = $"ER-{yr}-0033",
                    ProgramID = edutech.ProgramID,
                    CategoryID = supCat.CategoryID,
                    RequestedBy = coord1.UserID,
                    Amount = 22_500.00m,
                    Purpose = "Networking switches and structured Ethernet cabling for community ICT hub",
                    DateRequested = DateTime.Today.AddDays(-2),
                    RequiredApprovals = 1,
                    Status = "Returned",
                    RevisionNotes = "Please attach an itemized supplier quotation and clarify installation timeline."
                });
                db.SaveChanges();
            }
        }

        // Seed Verified ExpenseLiquidations for all Disbursed requests on Closed programs (satisfies Liquidation Closure Rule)
        var closedProgIds = db.Programs.AsNoTracking().Where(p => p.Status == "Closed").Select(p => p.ProgramID).ToHashSet();
        var existingLiqReqIds = db.ExpenseLiquidations.AsNoTracking().Select(l => l.RequestID).ToHashSet();
        var closedDisbReqs = db.ExpenseRequests.AsNoTracking()
            .Where(r => closedProgIds.Contains(r.ProgramID) && r.Status == "Disbursed" && !existingLiqReqIds.Contains(r.RequestID))
            .ToList();
        int liqSeq = db.ExpenseLiquidations.Count() + 1;
        foreach (var req in closedDisbReqs)
        {
            var disb = db.Disbursements.AsNoTracking().FirstOrDefault(d => d.RequestID == req.RequestID);
            var fin = db.Users.AsNoTracking().FirstOrDefault(u => u.OrgID == req.OrgID && u.RoleID == Roles.FinanceOfficer && u.Status == "Active");
            if (disb == null || fin == null) continue;
            db.ExpenseLiquidations.Add(new ExpenseLiquidation
            {
                OrgID = req.OrgID,
                RequestID = req.RequestID,
                LiquidationNo = $"LQ-{yr}-{liqSeq++:0000}",
                SubmittedBy = req.RequestedBy,
                ReviewedBy = fin.UserID,
                DisbursedAmount = disb.Amount,
                ActualSpent = disb.Amount,
                UnusedAmount = 0m,
                ReturnMethod = "None",
                DateSubmitted = disb.DisbursementDate.AddDays(3),
                Status = "Verified",
                ExpenseBreakdown = "Complete official receipts submitted and verified prior to program closure.",
                SettlementNotes = "Zero unused balance.",
                ReviewerRemarks = "Verified 100% receipt parity.",
                ReviewedDate = disb.DisbursementDate.AddDays(4)
            });
            existingLiqReqIds.Add(req.RequestID);
        }

        // Seed 1 Submitted ExpenseLiquidation on Hope Foundation so Finance verification & Coordinator tracking are immediately demonstrable
        if (hopeReturnedCheck != null && !db.ExpenseLiquidations.Any(l => l.OrgID == hopeReturnedCheck.OrgID && l.Status == "Submitted"))
        {
            var hopeDisbReq = db.ExpenseRequests.AsNoTracking()
                .FirstOrDefault(r => r.OrgID == hopeReturnedCheck.OrgID && !closedProgIds.Contains(r.ProgramID) && r.Status == "Disbursed" && !existingLiqReqIds.Contains(r.RequestID));
            if (hopeDisbReq != null)
            {
                var disb = db.Disbursements.AsNoTracking().FirstOrDefault(d => d.RequestID == hopeDisbReq.RequestID);
                if (disb != null && disb.Amount > 500m)
                {
                    db.ExpenseLiquidations.Add(new ExpenseLiquidation
                    {
                        OrgID = hopeReturnedCheck.OrgID,
                        RequestID = hopeDisbReq.RequestID,
                        LiquidationNo = $"LQ-{yr}-{liqSeq++:0000}",
                        SubmittedBy = hopeDisbReq.RequestedBy,
                        DisbursedAmount = disb.Amount,
                        ActualSpent = disb.Amount - 500m,
                        UnusedAmount = 500m,
                        ReturnMethod = "Returned to Fund",
                        DateSubmitted = DateTime.Today.AddDays(-1),
                        Status = "Submitted",
                        ExpenseBreakdown = "Supplier volume discount saved ₱500.00; receipts verified.",
                        SettlementNotes = $"Returned unspent cash under settlement RET-{yr}-0001."
                    });
                }
            }
        }
        db.SaveChanges();
    }
}

// =====================================================================================
//  ONLINE / OFFLINE CLOUD CONNECTIVITY MONITOR
// =====================================================================================
public static class ConnectivityService
{
    public record CloudStatus(bool IsOnline, bool IsSyncing, DateTime? LastChecked, DateTime? LastSynced,
        int PendingCount, string StatusLabel, string DetailText, string? LastError);

    static readonly object _gate = new();
    static CancellationTokenSource? _debounceCts;
    static CloudStatus _current = new(false, false, null, null, 0, "Checking...", "Checking cloud database availability...", null);

    public static CloudStatus Current { get { lock (_gate) return _current; } }
    public static event Action<CloudStatus>? StatusChanged;

    public static string SafeHostName()
    {
        try
        {
            var sb = new SqlConnectionStringBuilder(AppConfig.CloudConnection);
            return string.IsNullOrWhiteSpace(sb.DataSource) ? "Cloud Database" : $"{sb.DataSource} ({sb.InitialCatalog})";
        }
        catch { return "Cloud Database"; }
    }

    static void SetStatus(CloudStatus next)
    {
        lock (_gate) _current = next;
        try { StatusChanged?.Invoke(next); } catch { }
    }

    static int SafePendingCount()
    {
        try
        {
            using var db = Db.Unfiltered();
            return db.Organizations.Count(x => x.SyncStatus == "Pending")
                 + db.Users.Count(x => x.SyncStatus == "Pending")
                 + db.Donors.Count(x => x.SyncStatus == "Pending")
                 + db.Programs.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseCategories.Count(x => x.SyncStatus == "Pending")
                 + db.ProgramCoordinators.Count(x => x.SyncStatus == "Pending")
                 + db.Donations.Count(x => x.SyncStatus == "Pending")
                 + db.FundAllocations.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseRequests.Count(x => x.SyncStatus == "Pending")
                 + db.ExpenseApprovals.Count(x => x.SyncStatus == "Pending")
                 + db.Disbursements.Count(x => x.SyncStatus == "Pending");
        }
        catch { return 0; }
    }

    public static void MarkSynced(int pendingNow)
    {
        var now = DateTime.Now;
        var label = pendingNow > 0 ? $"Online • {pendingNow} Pending" : "Online • Cloud Synced";
        var detail = $"Connected to {SafeHostName()}. Last synced at {now:h:mm tt}.";
        SetStatus(new CloudStatus(true, false, now, now, pendingNow, label, detail, null));
    }

    public static void MarkError(string? error)
    {
        var now = DateTime.Now;
        int pend = SafePendingCount();
        var label = pend > 0 ? $"Offline • Saved Locally ({pend})" : "Offline • Local Mode";
        var detail = $"Cloud database unreachable right now. All edits are saved safely on this PC{(pend > 0 ? $" ({pend} waiting to sync)" : "")}.";
        SetStatus(new CloudStatus(false, false, now, Current.LastSynced, pend, label, detail, error));
    }

    public static void NotifyLocalChange()
    {
        int pend = SafePendingCount();
        var cur = Current;
        var label = cur.IsOnline
            ? (pend > 0 ? $"Online • Syncing ({pend})..." : "Online • Cloud Synced")
            : $"Offline • Saved Locally ({pend})";
        var detail = cur.IsOnline
            ? "New local changes saved. Synchronizing automatically with the cloud database..."
            : $"No cloud connection right now. {pend} change(s) saved safely offline on this PC and will sync automatically when online.";
        SetStatus(cur with { PendingCount = pend, StatusLabel = label, DetailText = detail });

        CancellationToken token;
        lock (_gate)
        {
            _debounceCts?.Cancel();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000, token);
                if (!token.IsCancellationRequested)
                    await ProbeAsync(autoSyncPending: true);
            }
            catch { }
        });
    }

    public static async Task<CloudStatus> ProbeAsync(bool autoSyncPending = false)
    {
        int pendBefore = SafePendingCount();
        bool online = false;
        string? err = null;

        try
        {
            var csb = new SqlConnectionStringBuilder(AppConfig.CloudConnection) { ConnectTimeout = 4 };
            await using var conn = new SqlConnection(csb.ConnectionString);
            await conn.OpenAsync();
            online = true;
        }
        catch (Exception ex)
        {
            online = false;
            err = ex.Message;
        }

        var now = DateTime.Now;
        if (online && autoSyncPending && pendBefore > 0)
        {
            SetStatus(new CloudStatus(true, true, now, Current.LastSynced, pendBefore,
                $"Online • Syncing ({pendBefore})...", $"Syncing {pendBefore} pending change(s) with {SafeHostName()}...", null));
            try
            {
                var outcome = SyncService.SyncNow(allowSystemAuto: true);
                if (outcome.Success) return Current;
            }
            catch (Exception ex)
            {
                err = ex.Message;
            }
        }

        int pendAfter = SafePendingCount();
        CloudStatus next = online
            ? new CloudStatus(true, false, now, Current.LastSynced, pendAfter,
                pendAfter > 0 ? $"Online • {pendAfter} Pending" : "Online • Cloud Synced",
                pendAfter > 0
                    ? $"Cloud connected ({SafeHostName()}). {pendAfter} change(s) waiting to sync."
                    : $"Connected to {SafeHostName()}. Local and cloud records are in sync.", null)
            : new CloudStatus(false, false, now, Current.LastSynced, pendAfter,
                pendAfter > 0 ? $"Offline • Saved Locally ({pendAfter})" : "Offline • Local Mode",
                $"Working offline: your data is saved safely on this PC{(pendAfter > 0 ? $" ({pendAfter} pending upload when internet returns)" : "")}.",
                err);

        SetStatus(next);
        return next;
    }
}
