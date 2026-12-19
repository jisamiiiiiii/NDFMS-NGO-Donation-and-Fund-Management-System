using Microsoft.EntityFrameworkCore;
using NDFMS.Data;
using NDFMS.Models;

namespace NDFMS.Services;

public record ProgramBalance(Models.Program Program, decimal Allocated, decimal Disbursed, decimal Committed, decimal Pending, decimal ReturnedFromLiquidation = 0m)
{
    /// <summary>Fund Balance = Active allocations - Gross disbursements + Verified liquidation unused returns.</summary>
    public decimal FundBalance => Allocated - Disbursed + ReturnedFromLiquidation;
    /// <summary>Available Balance = Fund Balance - Committed.</summary>
    public decimal Available => FundBalance - Committed;
}

/// <summary>Appendix C - Fund formulas. Balances are always computed from committed transactions, never stored.</summary>
public static class Funds
{
    public static List<ProgramBalance> Balances(AppDbContext db, IEnumerable<int>? onlyPrograms = null)
    {
        var programs = db.Programs.AsNoTracking().ToList();
        if (onlyPrograms != null) { var set = onlyPrograms.ToHashSet(); programs = programs.Where(p => set.Contains(p.ProgramID)).ToList(); }
        var alloc = db.FundAllocations.AsNoTracking().Where(a => a.Status == "Active").Select(a => new { a.ProgramID, a.AllocatedAmount }).ToList();
        var reqs = db.ExpenseRequests.AsNoTracking().Select(r => new { r.RequestID, r.ProgramID, r.Amount, r.Status }).ToList();
        var disb = db.Disbursements.AsNoTracking().Select(d => new { d.RequestID, d.Amount }).ToList();
        var liqReturns = db.ExpenseLiquidations.AsNoTracking()
            .Where(l => l.Status == "Verified" && l.ReturnMethod == "Returned to Fund" && l.UnusedAmount > 0)
            .Select(l => new { l.RequestID, l.UnusedAmount }).ToList();
        var reqProgram = reqs.ToDictionary(r => r.RequestID, r => r.ProgramID);

        return programs.Select(p =>
        {
            var progReqs = reqs.Where(r => r.ProgramID == p.ProgramID).ToList();
            decimal committed = 0m;
            foreach (var r in progReqs.Where(r => r.Status == "Approved" || r.Status == "Partially Disbursed"))
            {
                decimal alreadyDisb = disb.Where(d => d.RequestID == r.RequestID).Sum(d => d.Amount);
                committed += Math.Max(0m, r.Amount - alreadyDisb);
            }
            return new ProgramBalance(p,
                alloc.Where(a => a.ProgramID == p.ProgramID).Sum(a => a.AllocatedAmount),
                disb.Where(d => reqProgram.TryGetValue(d.RequestID, out var pid) && pid == p.ProgramID).Sum(d => d.Amount),
                committed,
                progReqs.Where(r => r.Status == "Pending" || r.Status == "Partially Approved").Sum(r => r.Amount),
                liqReturns.Where(l => reqProgram.TryGetValue(l.RequestID, out var pid) && pid == p.ProgramID).Sum(l => l.UnusedAmount));
        }).OrderBy(b => b.Program.ProgramName).ToList();
    }

    public static ProgramBalance Balance(AppDbContext db, int programId)
        => Balances(db, [programId]).FirstOrDefault() ?? throw new BusinessException("Program not found.");

    /// <summary>Unallocated (General donation) = Amount - Sum of Active allocations. A voided donation = 0.</summary>
    public static decimal Unallocated(AppDbContext db, Donation d)
    {
        if (d.Status == "Voided") return 0;
        var used = db.FundAllocations.AsNoTracking().Where(a => a.DonationID == d.DonationID && a.Status == "Active")
            .Select(a => a.AllocatedAmount).ToList().Sum();
        return d.Amount - used;
    }

    public static Dictionary<int, decimal> UnallocatedAll(AppDbContext db)
    {
        var alloc = db.FundAllocations.AsNoTracking().Where(a => a.Status == "Active").Select(a => new { a.DonationID, a.AllocatedAmount }).ToList();
        return db.Donations.AsNoTracking().Select(d => new { d.DonationID, d.Amount, d.Status }).ToList()
            .ToDictionary(d => d.DonationID, d => d.Status == "Voided" ? 0 : d.Amount - alloc.Where(a => a.DonationID == d.DonationID).Sum(a => a.AllocatedAmount));
    }
}

// =====================================================================================
//  USER AND ACCESS MANAGEMENT
// =====================================================================================
public static class AuthService
{
    public const int MaxAttempts = 5;

    /// <summary>UC-01 Log In (includes Validate Credentials, Check Account Status).</summary>
    public static void Login(string userName, string password)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
            throw new BusinessException("Please enter your username and password.");
        using var db = Db.Unfiltered();
        var key = userName.Trim().ToLower();
        var u = db.Users.Include(x => x.Organization).FirstOrDefault(x => x.UserName.ToLower() == key)
                ?? throw new BusinessException("Invalid username or password.");

        if (u.Status == "Locked") throw new BusinessException("Account locked, contact your Administrator.");
        if (u.Status == "Inactive" && u.LastLogin == null && u.RoleID > Roles.Administrator)
            throw new BusinessException("Your account is pending Administrator activation. Please contact your organization Administrator.");
        if (u.Status == "Inactive") throw new BusinessException("This account is inactive. Contact your Administrator.");

        if (!PasswordHasher.Verify(password, u.PasswordHash))
        {
            u.FailedAttempts++;
            var locked = u.FailedAttempts >= MaxAttempts;
            if (locked) u.Status = "Locked";
            Audit.Write(db, "Login", "Users", u.UserID,
                locked ? $"Account locked after {MaxAttempts} failed login attempts" : $"Failed login attempt ({u.FailedAttempts}/{MaxAttempts})",
                u.OrgID, u.UserID);
            db.SaveChanges();
            if (locked) throw new BusinessException("Account locked, contact your Administrator.");
            var left = MaxAttempts - u.FailedAttempts;
            throw new BusinessException($"Wrong password. {left} attempt{(left == 1 ? "" : "s")} left before the account is locked.");
        }
        if (u.OrgID != null && u.Organization?.Status != "Active")
        {
            var orgMsg = u.Organization?.Status switch
            {
                "Suspended" => "Your organization is currently suspended. Contact the Super Admin.",
                "Archived" => "Your organization has been archived. Contact the Super Admin.",
                _ => "Your organization is inactive. Contact the Super Admin."
            };
            throw new BusinessException(orgMsg);
        }

        u.FailedAttempts = 0;
        u.LastLogin = DateTime.Now;
        u.ActivatedAt ??= DateTime.Now;
        Session.Start(u, u.Organization?.OrgName ?? "System");
        Audit.Write(db, "Login", "Users", u.UserID, $"{u.UserName} logged in as {Roles.Name(u.RoleID)} (Desktop Client)");
        db.SaveChanges();
    }

    /// <summary>UC-02 Log Out.</summary>
    public static void Logout() => Session.End();

    /// <summary>Change Password + Recovery Token Support.</summary>
    public static void ChangePassword(string current, string next, string confirm)
    {
        Guard.VerifyLiveSession();
        if (next != confirm) throw new BusinessException("New password and confirmation do not match.");
        PasswordHasher.ValidateStrength(next);
        using var db = Db.Unfiltered();
        var u = db.Users.Find(Session.UserID)!;
        if (!PasswordHasher.Verify(current, u.PasswordHash)) throw new BusinessException("Current password is incorrect.");
        u.PasswordHash = PasswordHasher.Hash(next);
        Audit.Write(db, "Update", "Users", u.UserID, "Changed own password");
        db.SaveChanges();
    }

    public record LoginHistoryRow(DateTime LogDate, string UserName, string Outcome, string Details)
    {
        public string DateText => Fmt.DateTime(LogDate);
    }

    public static List<LoginHistoryRow> LoginHistory(int? targetUserId = null, int take = 50)
    {
        Guard.VerifyLiveSession();
        int uid = targetUserId ?? Session.UserID;
        if (uid != Session.UserID)
            Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);

        using var db = Db.Unfiltered();
        var target = db.Users.AsNoTracking().FirstOrDefault(u => u.UserID == uid) ?? throw new BusinessException("User not found.");
        if (Session.RoleID == Roles.Administrator && target.OrgID != Session.OrgID)
            throw new UnauthorizedAccessException("Access denied: user belongs to another organization.");

        return db.AuditLogs.AsNoTracking()
            .Where(a => a.TableName == "Users" && a.Action == "Login" && a.RecordID == uid)
            .OrderByDescending(a => a.LogID)
            .Take(take)
            .ToList()
            .Select(a =>
            {
                var det = a.Details ?? "";
                string outcome = det.Contains("locked", StringComparison.OrdinalIgnoreCase) ? "Locked"
                    : det.Contains("Failed", StringComparison.OrdinalIgnoreCase) ? "Failed"
                    : "Success";
                return new LoginHistoryRow(a.LogDate, target.UserName, outcome, det);
            }).ToList();
    }

    public static (string Token, DateTime ExpiresAt) GenerateRecoveryToken(int targetUserId)
    {
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        using var db = Db.Unfiltered();
        var u = db.Users.Find(targetUserId) ?? throw new BusinessException("User not found.");
        if (Session.RoleID == Roles.Administrator && (u.OrgID != Session.OrgID || Roles.Level(u.RoleID) <= Session.Level))
            throw new UnauthorizedAccessException("Cannot issue a recovery token for this user.");
        if (Session.RoleID == Roles.SuperAdmin && u.RoleID != Roles.Administrator)
            throw new UnauthorizedAccessException("Super Admin issues recovery tokens for Organization Administrators only.");

        var token = "REC-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5));
        var expires = DateTime.Now.AddMinutes(15);
        u.RecoveryToken = token;
        u.RecoveryTokenExpiresAt = expires;
        Audit.Write(db, "Update", "Users", u.UserID, $"Issued 15-minute password recovery token for '{u.UserName}'", u.OrgID);
        db.SaveChanges();
        return (token, expires);
    }

    public static void ResetWithRecoveryToken(string userName, string token, string newPassword, string confirmPassword)
    {
        userName = (userName ?? "").Trim();
        token = (token ?? "").Trim();
        if (string.IsNullOrEmpty(userName) || string.IsNullOrEmpty(token))
            throw new BusinessException("Username and recovery token are required.");
        if (newPassword != confirmPassword)
            throw new BusinessException("New password and confirmation do not match.");
        PasswordHasher.ValidateStrength(newPassword);

        using var db = Db.Unfiltered();
        var lower = userName.ToLower();
        var u = db.Users.Include(x => x.Organization).FirstOrDefault(x => x.UserName.ToLower() == lower)
            ?? throw new BusinessException("Invalid username or recovery token.");

        if (string.IsNullOrEmpty(u.RecoveryToken) || u.RecoveryTokenExpiresAt == null || u.RecoveryTokenExpiresAt < DateTime.Now)
            throw new BusinessException("Recovery token has expired or was not issued. Request a new token from your Administrator.");
        if (!string.Equals(u.RecoveryToken, token, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("Invalid recovery token.");
        if (u.OrgID != null && u.Organization?.Status != "Active")
            throw new BusinessException($"Cannot recover password while organization is {u.Organization?.Status ?? "Inactive"}.");

        u.PasswordHash = PasswordHasher.Hash(newPassword);
        u.RecoveryToken = null;
        u.RecoveryTokenExpiresAt = null;
        u.FailedAttempts = 0;
        if (u.Status == "Locked") u.Status = "Active";
        Audit.Write(db, "Update", "Users", u.UserID, $"Password recovered via expiring verification token for '{u.UserName}'", u.OrgID, u.UserID);
        db.SaveChanges();
    }
}

public static class OrgService
{
    public static readonly string[] DefaultCategories = ["Supplies", "Transportation", "Honorarium", "Food", "Utilities", "Venue and Logistics"];

    public record OrgSummaryRow(int OrgID, string OrgName, string Address, string ContactNo, decimal ApprovalThreshold, string Status,
        int AdminCount, int OpenRequests, DateTime? LastActivity, int ActiveUsers = 0, int RecordCount = 0)
    {
        public string ThresholdText => Fmt.Peso(ApprovalThreshold);
        public string LastActivityText => LastActivity is DateTime d ? Fmt.DateTime(d) : "No activity";
    }

    public static List<Organization> List()
    {
        Guard.Require(Permission.ManageOrganizations);
        using var db = Db.Unfiltered();
        return db.Organizations.AsNoTracking().OrderBy(o => o.OrgName).ToList();
    }

    public static List<OrgSummaryRow> ListSummary()
    {
        Guard.Require(Permission.ManageOrganizations);
        using var db = Db.Unfiltered();
        var orgs = db.Organizations.AsNoTracking().OrderBy(o => o.OrgName).ToList();
        var activeUsersAll = db.Users.AsNoTracking().Where(u => u.OrgID != null && u.Status == "Active")
            .GroupBy(u => u.OrgID!.Value).ToDictionary(g => g.Key, g => g.Count());
        var admins = db.Users.AsNoTracking().Where(u => u.RoleID == Roles.Administrator && u.Status == "Active")
            .GroupBy(u => u.OrgID).ToDictionary(g => g.Key ?? 0, g => g.Count());
        var openReqs = db.ExpenseRequests.AsNoTracking()
            .Where(r => r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Approved" || r.Status == "Returned")
            .GroupBy(r => r.OrgID).ToDictionary(g => g.Key, g => g.Count());
        var donorCounts = db.Donors.AsNoTracking().GroupBy(x => x.OrgID).ToDictionary(g => g.Key, g => g.Count());
        var progCounts = db.Programs.AsNoTracking().GroupBy(x => x.OrgID).ToDictionary(g => g.Key, g => g.Count());
        var donCounts = db.Donations.AsNoTracking().GroupBy(x => x.OrgID).ToDictionary(g => g.Key, g => g.Count());
        var reqCounts = db.ExpenseRequests.AsNoTracking().GroupBy(x => x.OrgID).ToDictionary(g => g.Key, g => g.Count());
        var lastAudit = db.AuditLogs.AsNoTracking().Where(a => a.OrgID != null)
            .GroupBy(a => a.OrgID!.Value).ToDictionary(g => g.Key, g => (DateTime?)g.Max(x => x.LogDate));

        return orgs.Select(o => new OrgSummaryRow(
            o.OrgID, o.OrgName, o.Address ?? "-", o.ContactNo ?? "-", o.ApprovalThreshold, o.Status,
            admins.GetValueOrDefault(o.OrgID, 0),
            openReqs.GetValueOrDefault(o.OrgID, 0),
            lastAudit.GetValueOrDefault(o.OrgID),
            activeUsersAll.GetValueOrDefault(o.OrgID, 0),
            donorCounts.GetValueOrDefault(o.OrgID, 0) + progCounts.GetValueOrDefault(o.OrgID, 0) +
            donCounts.GetValueOrDefault(o.OrgID, 0) + reqCounts.GetValueOrDefault(o.OrgID, 0))).ToList();
    }

    public static int OpenRequestCount(int orgId)
    {
        Guard.Require(Permission.ManageOrganizations);
        using var db = Db.Unfiltered();
        return db.ExpenseRequests.Count(r => r.OrgID == orgId &&
            (r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Approved" || r.Status == "Returned"));
    }

    public static Organization SaveWithAdmin(string orgName, string? address, string? contact,
        string? adminFullName, string? adminUserName, string? adminPassword)
    {
        Guard.Require(Permission.ManageOrganizations);
        orgName = orgName.Trim();
        if (orgName.Length < 3) throw new BusinessException("NGO name is required (at least 3 characters).");
        if (!string.IsNullOrWhiteSpace(contact) && !System.Text.RegularExpressions.Regex.IsMatch(contact.Trim(), @"^[0-9+\-\s()]{7,20}$"))
            throw new BusinessException("Contact number may contain digits, spaces, +, - and parentheses only.");

        bool createAdmin = !string.IsNullOrWhiteSpace(adminUserName) || !string.IsNullOrWhiteSpace(adminFullName);
        if (createAdmin)
        {
            Guard.Require(Permission.ManageAdmins);
            if (string.IsNullOrWhiteSpace(adminFullName) || adminFullName.Trim().Length < 2)
                throw new BusinessException("Administrator full name is required.");
            if (string.IsNullOrWhiteSpace(adminUserName) || adminUserName.Trim().Length < 4 ||
                !System.Text.RegularExpressions.Regex.IsMatch(adminUserName.Trim(), @"^[A-Za-z0-9._@\-]+$"))
                throw new BusinessException("Administrator username must be at least 4 characters (letters, numbers, . _ - @).");
            if (string.IsNullOrEmpty(adminPassword))
                throw new BusinessException("Administrator password is required.");
            PasswordHasher.ValidateStrength(adminPassword);
        }

        using var db = Db.Unfiltered();
        var lowerOrg = orgName.ToLower();
        if (db.Organizations.Any(o => o.OrgName.ToLower() == lowerOrg))
            throw new BusinessException("An NGO with this name already exists.");
        if (createAdmin)
        {
            var lowerU = adminUserName!.Trim().ToLower();
            if (db.Users.Any(u => u.UserName.ToLower() == lowerU))
                throw new BusinessException("Administrator username is already taken.");
        }

        using var tx = db.Database.BeginTransaction();
        var org = new Organization { OrgName = orgName, Address = address?.Trim(), ContactNo = contact?.Trim(), ApprovalThreshold = 0, Status = "Active" };
        db.Organizations.Add(org);
        db.SaveChanges();

        db.Donors.Add(new Donor { OrgID = org.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" });
        foreach (var c in DefaultCategories) db.ExpenseCategories.Add(new ExpenseCategory { OrgID = org.OrgID, CategoryName = c });
        Audit.Write(db, "Create", "Organizations", org.OrgID, $"Created NGO '{orgName}' (seeded Anonymous Donor and {DefaultCategories.Length} categories)", null);

        if (createAdmin)
        {
            var nu = new User
            {
                OrgID = org.OrgID, RoleID = Roles.Administrator, FullName = adminFullName!.Trim(),
                UserName = adminUserName!.Trim(), PasswordHash = PasswordHasher.Hash(adminPassword!), Status = "Active"
            };
            db.Users.Add(nu);
            db.SaveChanges();
            Audit.Write(db, "Create", "Users", nu.UserID, $"Created Administrator '{nu.UserName}' during NGO onboarding for {org.OrgName}", org.OrgID);
        }
        db.SaveChanges();
        tx.Commit();
        return org;
    }

    /// <summary>Manage organization status lifecycle (Active, Suspended, Inactive, Archived).</summary>
    public static Organization Save(int? orgId, string name, string? address, string? contact)
    {
        Guard.Require(Permission.ManageOrganizations);
        name = name.Trim();
        if (name.Length < 3) throw new BusinessException("NGO name is required (at least 3 characters).");
        if (!string.IsNullOrWhiteSpace(contact) && !System.Text.RegularExpressions.Regex.IsMatch(contact.Trim(), @"^[0-9+\-\s()]{7,20}$"))
            throw new BusinessException("Contact number may contain digits, spaces, +, - and parentheses only.");
        using var db = Db.Unfiltered();
        var lower = name.ToLower();
        if (db.Organizations.Any(o => o.OrgName.ToLower() == lower && o.OrgID != (orgId ?? 0)))
            throw new BusinessException("An NGO with this name already exists.");

        if (orgId is int id)
        {
            var o = db.Organizations.Find(id) ?? throw new BusinessException("NGO not found.");
            var old = $"{o.OrgName} | {o.Address} | {o.ContactNo}";
            o.OrgName = name; o.Address = address?.Trim(); o.ContactNo = contact?.Trim();
            Audit.WriteChange(db, "Update", "Organizations", o.OrgID, $"Updated organization '{o.OrgName}'", old, $"{name} | {address} | {contact}", null, null);
            db.SaveChanges();
            return o;
        }
        using var tx = db.Database.BeginTransaction();
        var org = new Organization { OrgName = name, Address = address?.Trim(), ContactNo = contact?.Trim(), ApprovalThreshold = 0, Status = "Active" };
        db.Organizations.Add(org);
        db.SaveChanges();
        db.Donors.Add(new Donor { OrgID = org.OrgID, DonorType = "Anonymous", DonorName = "Anonymous Donor", Status = "Active" });
        foreach (var c in DefaultCategories) db.ExpenseCategories.Add(new ExpenseCategory { OrgID = org.OrgID, CategoryName = c });
        Audit.Write(db, "Create", "Organizations", org.OrgID, $"Created NGO '{name}' (seeded Anonymous Donor and {DefaultCategories.Length} categories)", null);
        db.SaveChanges();
        tx.Commit();
        return org;
    }

    public static void SetStatus(int orgId, string status, string? reason = null)
    {
        Guard.Require(Permission.ManageOrganizations);
        if (status is not ("Active" or "Inactive" or "Suspended" or "Archived"))
            throw new BusinessException("Organization status must be Active, Suspended, Inactive, or Archived.");
        if (status != "Active" && string.IsNullOrWhiteSpace(reason))
            throw new BusinessException($"Please enter a reason before setting an organization to {status}.");

        using var db = Db.Unfiltered();
        var o = db.Organizations.Find(orgId) ?? throw new BusinessException("NGO not found.");
        if (o.Status == status) return;
        var prev = o.Status;
        o.Status = status;
        Audit.WriteChange(db, "Update", "Organizations", o.OrgID, $"Organization '{o.OrgName}' status updated", prev, status, reason, null);
        db.SaveChanges();
    }

    public record OrgSuspensionImpact(int OrgID, string OrgName, string CurrentStatus, int ActiveUsers, int OpenRequests, int PendingSyncOps, string PreservationNotice);
    public record OrgHealthRow(int OrgID, string OrgName, string Status, string SyncHealth, string BackupHealth, string SecurityHealth, int PendingOps, int LockedUsers, int OpenRequests);

    public static OrgSuspensionImpact SuspensionPreview(int orgId)
    {
        Guard.Require(Permission.ManageOrganizations);
        using var db = Db.Unfiltered();
        var o = db.Organizations.AsNoTracking().FirstOrDefault(x => x.OrgID == orgId) ?? throw new BusinessException("NGO not found.");
        int activeUsers = db.Users.Count(u => u.OrgID == orgId && u.Status == "Active");
        int openReqs = db.ExpenseRequests.Count(r => r.OrgID == orgId && (r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Approved" || r.Status == "Returned"));
        int pendingSync = db.SyncQueue.Count(q => q.OrgID == orgId && q.SyncStatus != "Synced");
        return new OrgSuspensionImpact(o.OrgID, o.OrgName, o.Status, activeUsers, openReqs, pendingSync,
            "All historical financial records and audit logs remain preserved cleanly, while active user sessions and new transactions are blocked immediately.");
    }

    public static List<OrgHealthRow> ListHealthSummary()
    {
        Guard.Require(Permission.ManageOrganizations);
        using var db = Db.Unfiltered();
        var orgs = db.Organizations.AsNoTracking().OrderBy(o => o.OrgName).ToList();
        var lastBackupOk = db.BackupHistory.AsNoTracking().OrderByDescending(b => b.BackupID).FirstOrDefault()?.Succeeded;
        var backupHealth = lastBackupOk == true ? "Verified" : lastBackupOk == false ? "Failed" : "Not Run";

        return orgs.Select(o =>
        {
            int pending = db.SyncQueue.Count(q => q.OrgID == o.OrgID && q.SyncStatus != "Synced");
            bool syncFailed = db.SyncLogs.AsNoTracking().Any(s => s.OrgID == o.OrgID && s.Result == "Failed");
            int locked = db.Users.Count(u => u.OrgID == o.OrgID && u.Status == "Locked");
            int openReqs = db.ExpenseRequests.Count(r => r.OrgID == o.OrgID && (r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Approved" || r.Status == "Returned"));

            string syncState = o.Status != "Active" ? "Restricted"
                : syncFailed ? "Warning"
                : pending > 0 ? "Pending"
                : "Healthy";
            string secState = locked > 0 || o.Status != "Active" ? "Review" : "Normal";
            return new OrgHealthRow(o.OrgID, o.OrgName, o.Status, syncState, backupHealth, secState, pending, locked, openReqs);
        }).ToList();
    }

    public static void ExportOrgDataPackage(int orgId, string destPath)
    {
        Guard.Require(Permission.ExportOrgData);
        using var db = Db.Unfiltered();
        var org = db.Organizations.AsNoTracking().FirstOrDefault(o => o.OrgID == orgId) ?? throw new BusinessException("NGO not found.");
        var pkg = new
        {
            ExportedAt = DateTime.Now,
            ExportedBy = Session.UserName,
            SchemaVersion = SchemaInfo.CurrentSchemaVersion,
            Organization = org,
            Users = db.Users.AsNoTracking().Where(u => u.OrgID == orgId).Select(u => new { u.UserID, u.FullName, u.UserName, u.RoleID, u.Status, u.LastLogin }).ToList(),
            Donors = db.Donors.AsNoTracking().Where(d => d.OrgID == orgId).ToList(),
            Programs = db.Programs.AsNoTracking().Where(p => p.OrgID == orgId).ToList(),
            Donations = db.Donations.AsNoTracking().Where(d => d.OrgID == orgId).ToList(),
            FundAllocations = db.FundAllocations.AsNoTracking().Where(a => a.OrgID == orgId).ToList(),
            ExpenseRequests = db.ExpenseRequests.AsNoTracking().Where(r => r.OrgID == orgId).ToList(),
            Disbursements = db.Disbursements.AsNoTracking().Where(d => d.OrgID == orgId).ToList(),
            Liquidations = db.ExpenseLiquidations.AsNoTracking().Where(l => l.OrgID == orgId).ToList(),
            AuditCount = db.AuditLogs.Count(a => a.OrgID == orgId)
        };
        System.IO.File.WriteAllText(destPath, System.Text.Json.JsonSerializer.Serialize(pkg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Audit.Write(db, "Export", "Organizations", orgId, $"Exported organization data archive for '{org.OrgName}' to {System.IO.Path.GetFileName(destPath)}", null);
        db.SaveChanges();
    }
}

public static class UserService
{
    public record UserRow(int UserID, string FullName, string UserName, int RoleID, string RoleName, string OrgName, int? OrgID, string Status, int FailedAttempts, DateTime? LastLogin)
    {
        public string LastLoginText => LastLogin is DateTime d ? Fmt.DateTime(d) : "Never";
        public bool IsLocked => Status == "Locked";
        public bool IsActive => Status == "Active";
        public bool IsInactive => Status == "Inactive";
    }

    /// <summary>Super Admin sees Administrators of every NGO; Administrator sees Level 3/4 users of own NGO.</summary>
    public static List<UserRow> List()
    {
        Guard.Role(Roles.SuperAdmin, Roles.Administrator);
        using var db = Db.Open();
        var q = db.Users.AsNoTracking().Include(u => u.Organization).AsQueryable();
        q = Session.RoleID == Roles.SuperAdmin ? q.Where(u => u.RoleID == Roles.Administrator) : q.Where(u => u.RoleID > Roles.Administrator);
        return q.OrderBy(u => u.FullName).ToList()
            .Select(u => new UserRow(u.UserID, u.FullName, u.UserName, u.RoleID, Roles.Name(u.RoleID), u.Organization?.OrgName ?? "-", u.OrgID, u.Status, u.FailedAttempts, u.LastLogin)).ToList();
    }

    static void CheckHierarchy(int targetRole, int? targetOrg)
    {
        // A user can create or edit only users at a lower level and in their own NGO.
        if (Session.RoleID == Roles.SuperAdmin)
        {
            if (targetRole != Roles.Administrator) throw new UnauthorizedAccessException("Super Admin manages Organization Administrators only.");
        }
        else if (Session.RoleID == Roles.Administrator)
        {
            if (Roles.Level(targetRole) <= Session.Level) throw new UnauthorizedAccessException("You can only manage users at a lower level.");
            if (targetOrg != Session.OrgID) throw new UnauthorizedAccessException("You can only manage users of your own NGO.");
        }
        else throw new UnauthorizedAccessException("Access denied.");
    }

    /// <summary>UC-06 Create Organization Administrator / UC-08..09 Manage User Accounts, Assign Roles.</summary>
    public static void Save(int? userId, int? orgId, int roleId, string fullName, string userName, string? password)
    {
        Guard.Role(Roles.SuperAdmin, Roles.Administrator);
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        if (Session.RoleID == Roles.Administrator) orgId = Session.OrgID;
        CheckHierarchy(roleId, orgId);
        fullName = fullName.Trim(); userName = userName.Trim();
        if (fullName.Length < 2) throw new BusinessException("Full name is required.");
        if (userName.Length < 4) throw new BusinessException("Username must be at least 4 characters.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(userName, @"^[A-Za-z0-9._@\-]+$"))
            throw new BusinessException("Username may contain letters, numbers, dot, dash, underscore and @ only.");
        if (orgId == null) throw new BusinessException("Please select the NGO.");

        using var db = Db.Unfiltered();
        var org = db.Organizations.Find(orgId) ?? throw new BusinessException("NGO not found.");
        var lower = userName.ToLower();
        if (db.Users.Any(u => u.UserName.ToLower() == lower && u.UserID != (userId ?? 0)))
            throw new BusinessException("Username is already taken (usernames are unique).");

        if (userId is int id)
        {
            var u = db.Users.Find(id) ?? throw new BusinessException("User not found.");
            CheckHierarchy(u.RoleID, u.OrgID);
            var old = $"{u.FullName}, {u.UserName}, {Roles.Name(u.RoleID)}";
            if (u.RoleID != roleId && roleId != Roles.ProgramCoordinator &&
                db.ProgramCoordinators.Any(pc => pc.UserID == u.UserID && pc.Status == "Active"))
                throw new BusinessException("Remove this user's program assignments before changing the role (only Program Coordinators can be assigned).");
            if (u.Status == "Active" && u.RoleID == Roles.ApprovingOfficer && roleId != Roles.ApprovingOfficer && org.ApprovalThreshold > 0)
            {
                var otherApprovers = db.Users.Count(x => x.OrgID == u.OrgID && x.RoleID == Roles.ApprovingOfficer && x.Status == "Active" && x.UserID != u.UserID);
                if (otherApprovers < 2)
                    throw new BusinessException("Cannot change role: the approval threshold requires at least 2 active Approving Officers. Set the threshold to 0 first or add another Approving Officer.");
            }
            u.FullName = fullName; u.UserName = userName; u.RoleID = roleId;
            if (!string.IsNullOrEmpty(password)) { PasswordHasher.ValidateStrength(password); u.PasswordHash = PasswordHasher.Hash(password); }
            Audit.Write(db, "Update", "Users", u.UserID, $"{old} -> {fullName}, {userName}, {Roles.Name(roleId)}", orgId);
            db.SaveChanges();
            return;
        }
        if (string.IsNullOrEmpty(password)) throw new BusinessException("Initial password is required.");
        PasswordHasher.ValidateStrength(password);
        var nu = new User { OrgID = orgId, RoleID = roleId, FullName = fullName, UserName = userName, PasswordHash = PasswordHasher.Hash(password), Status = "Active", ActivatedAt = DateTime.Now, InvitedByUserID = Session.UserID };
        db.Users.Add(nu);
        db.SaveChanges();
        Audit.Write(db, "Create", "Users", nu.UserID, $"Created {Roles.Name(roleId)} '{userName}' for {org.OrgName}", orgId);
        db.SaveChanges();
    }

    public static void InviteStaff(int roleId, string fullName, string userName, string tempPassword)
    {
        Guard.Require(Permission.ManageUsers);
        var orgId = Guard.Org();
        if (roleId is not (Roles.FinanceOfficer or Roles.ApprovingOfficer or Roles.ProgramCoordinator))
            throw new BusinessException("Invitations apply to Finance Officer, Approving Officer, and Program Coordinator accounts.");
        Save(null, orgId, roleId, fullName, userName, tempPassword);
    }

    public record UserActivityDetail(UserRow User, DateTime CreatedAt, DateTime? ActivatedAt,
        List<AuthService.LoginHistoryRow> Logins, List<AdminService.AuditRow> RecentChanges);

    public static UserActivityDetail GetAccountActivity(int userId)
    {
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        using var db = Db.Unfiltered();
        var u = LoadForChange(db, userId);
        var orgName = db.Organizations.AsNoTracking().Where(o => o.OrgID == u.OrgID).Select(o => o.OrgName).FirstOrDefault() ?? "-";
        var row = new UserRow(u.UserID, u.FullName, u.UserName, u.RoleID, Roles.Name(u.RoleID), orgName, u.OrgID, u.Status, u.FailedAttempts, u.LastLogin);
        var logins = AuthService.LoginHistory(userId, 20);
        var changes = db.AuditLogs.AsNoTracking().Include(a => a.User).Include(a => a.Organization)
            .Where(a => a.TableName == "Users" && a.RecordID == userId)
            .OrderByDescending(a => a.LogID).Take(20).ToList()
            .Select(a => new AdminService.AuditRow(a.LogID, a.LogDate, a.Organization?.OrgName ?? "System", a.User?.FullName ?? "-", a.Action, a.TableName, a.RecordID, a.Details ?? ""))
            .ToList();
        return new UserActivityDetail(row, u.CreatedAt, u.ActivatedAt, logins, changes);
    }

    static User LoadForChange(AppDbContext db, int userId)
    {
        var u = db.Users.Find(userId) ?? throw new BusinessException("User not found.");
        CheckHierarchy(u.RoleID, u.OrgID);
        return u;
    }

    public static int PendingStaffApprovalCount()
    {
        Guard.Role(Roles.Administrator);
        using var db = Db.Open();
        return db.Users.Count(u => u.RoleID > Roles.Administrator && u.Status == "Inactive" && u.LastLogin == null);
    }

    public static void SetStatus(int userId, string status)
    {
        Guard.Role(Roles.SuperAdmin, Roles.Administrator);
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        using var db = Db.Unfiltered();
        var u = LoadForChange(db, userId);
        if (u.UserID == Session.UserID && status != "Active")
            throw new BusinessException("You cannot deactivate your own active account.");

        if (status == "Inactive" && u.RoleID == Roles.Administrator)
        {
            var otherAdmins = db.Users.Count(x => x.OrgID == u.OrgID && x.RoleID == Roles.Administrator && x.Status == "Active" && x.UserID != u.UserID);
            if (otherAdmins == 0)
                throw new BusinessException("Cannot deactivate: this is the only active Administrator for this organization.");
        }
        if (status == "Inactive" && u.RoleID == Roles.ApprovingOfficer)
        {
            var org = db.Organizations.Find(u.OrgID)!;
            var activeApprovers = db.Users.Count(x => x.OrgID == u.OrgID && x.RoleID == Roles.ApprovingOfficer && x.Status == "Active" && x.UserID != u.UserID);
            if (org.ApprovalThreshold > 0 && activeApprovers < 2)
                throw new BusinessException("Cannot deactivate: the approval threshold requires at least 2 active Approving Officers. Set the threshold to 0 first or add another Approving Officer.");
        }
        Audit.Write(db, "Update", "Users", u.UserID, $"Status {u.Status} -> {status}", u.OrgID);
        u.Status = status;
        if (status == "Active")
        {
            u.FailedAttempts = 0;
            u.ActivatedAt ??= DateTime.Now;
        }
        db.SaveChanges();
    }

    /// <summary>Locked -> Active when unlocked by an Administrator (or Super Admin for Administrators).</summary>
    public static void Unlock(int userId)
    {
        Guard.Role(Roles.SuperAdmin, Roles.Administrator);
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        using var db = Db.Unfiltered();
        var u = LoadForChange(db, userId);
        if (u.Status != "Locked") throw new BusinessException("This account is not locked.");
        u.Status = "Active"; u.FailedAttempts = 0;
        Audit.Write(db, "Update", "Users", u.UserID, "Account unlocked (Locked -> Active)", u.OrgID);
        db.SaveChanges();
    }

    public static void ResetPassword(int userId, string newPassword)
    {
        Guard.Role(Roles.SuperAdmin, Roles.Administrator);
        Guard.Require(Session.RoleID == Roles.SuperAdmin ? Permission.ManageAdmins : Permission.ManageUsers);
        PasswordHasher.ValidateStrength(newPassword);
        using var db = Db.Unfiltered();
        var u = LoadForChange(db, userId);
        u.PasswordHash = PasswordHasher.Hash(newPassword);
        u.FailedAttempts = 0;
        if (u.Status == "Locked") u.Status = "Active";
        Audit.Write(db, "Update", "Users", u.UserID, "Password reset by " + Session.RoleName, u.OrgID);
        db.SaveChanges();
    }
}

// =====================================================================================
//  ADMINISTRATOR SETTINGS
// =====================================================================================
public static class AdminService
{
    public static Organization MyOrg()
    {
        var id = Guard.Org();
        using var db = Db.Unfiltered();
        return db.Organizations.AsNoTracking().First(o => o.OrgID == id);
    }

    public static int ActiveApprovers()
    {
        var id = Guard.Org();
        using var db = Db.Unfiltered();
        return db.Users.Count(u => u.OrgID == id && u.RoleID == Roles.ApprovingOfficer && u.Status == "Active");
    }

    /// <summary>UC-11 Set Approval Threshold. Above 0 only with 2+ active Approving Officers.</summary>
    public static List<UserService.UserRow> ApprovingOfficers()
    {
        var id = Guard.Org();
        using var db = Db.Unfiltered();
        return db.Users.AsNoTracking()
            .Where(u => u.OrgID == id && u.RoleID == Roles.ApprovingOfficer && u.Status == "Active")
            .OrderBy(u => u.FullName).ToList()
            .Select(u => new UserService.UserRow(u.UserID, u.FullName, u.UserName, u.RoleID, Roles.Name(u.RoleID), Session.OrgName, u.OrgID, u.Status, u.FailedAttempts, u.LastLogin))
            .ToList();
    }

    public static void SetThreshold(decimal value, string reason = "Updated dual-approval policy")
    {
        Guard.Require(Permission.ManageThreshold);
        var id = Guard.Org();
        value = decimal.Round(value, 2);
        reason = (reason ?? "").Trim();
        if (value < 0) throw new BusinessException("Threshold cannot be negative.");
        if (value > 9_999_999_999.99m) throw new BusinessException("Threshold is too large.");
        if (reason.Length < 3) throw new BusinessException("Please state the reason for changing the approval threshold.");

        using var db = Db.Unfiltered();
        if (value > 0 && db.Users.Count(u => u.OrgID == id && u.RoleID == Roles.ApprovingOfficer && u.Status == "Active") < 2)
            throw new BusinessException("The threshold can be set above 0 only if the NGO has at least 2 active Approving Officers.");
        var o = db.Organizations.Find(id)!;
        decimal oldVal = o.ApprovalThreshold;
        o.ApprovalThreshold = value;
        db.ThresholdHistories.Add(new ThresholdHistory
        {
            OrgID = id,
            ChangedBy = Session.UserID,
            OldThreshold = oldVal,
            NewThreshold = value,
            Reason = reason,
            ChangedAt = DateTime.Now
        });
        Audit.WriteChange(db, "Update", "Organizations", o.OrgID, "Updated approval threshold (applies to new/resubmitted requests)", Fmt.Peso(oldVal), Fmt.Peso(value), reason);
        db.SaveChanges();
    }

    public record ThresholdHistoryRow(DateTime ChangedAt, string ChangedBy, decimal OldThreshold, decimal NewThreshold, string Reason)
    {
        public string DateText => Fmt.DateTime(ChangedAt);
        public string OldText => Fmt.Peso(OldThreshold);
        public string NewText => Fmt.Peso(NewThreshold);
    }

    public static List<ThresholdHistoryRow> ThresholdHistoryList()
    {
        Guard.Org();
        using var db = Db.Open();
        return db.ThresholdHistories.AsNoTracking().Include(t => t.ChangedByUser)
            .OrderByDescending(t => t.ChangedAt).ToList()
            .Select(t => new ThresholdHistoryRow(t.ChangedAt, t.ChangedByUser?.FullName ?? "-", t.OldThreshold, t.NewThreshold, t.Reason))
            .ToList();
    }

    public static Organization UpdateOrgSettings(string currency, string timeZoneLabel, int fiscalYearStartMonth,
        decimal lowBalanceWarnPct, bool requireExpenseAttachment, int normalSlaDays)
    {
        Guard.Require(Permission.ManageOrgSettings);
        var id = Guard.Org();
        currency = string.IsNullOrWhiteSpace(currency) ? "PHP" : currency.Trim().ToUpperInvariant();
        timeZoneLabel = string.IsNullOrWhiteSpace(timeZoneLabel) ? "Asia/Manila" : timeZoneLabel.Trim();
        if (fiscalYearStartMonth < 1 || fiscalYearStartMonth > 12) throw new BusinessException("Fiscal year start month must be between 1 and 12.");
        if (lowBalanceWarnPct < 1 || lowBalanceWarnPct > 80) throw new BusinessException("Low-balance warning percentage must be between 1% and 80%.");
        if (normalSlaDays < 1 || normalSlaDays > 30) throw new BusinessException("Approval SLA turnaround must be between 1 and 30 working days.");

        using var db = Db.Unfiltered();
        var o = db.Organizations.Find(id) ?? throw new BusinessException("Organization not found.");
        o.Currency = currency;
        o.TimeZoneLabel = timeZoneLabel;
        o.FiscalYearStartMonth = fiscalYearStartMonth;
        o.LowBalanceWarnPct = decimal.Round(lowBalanceWarnPct, 2);
        o.RequireExpenseAttachment = requireExpenseAttachment;
        o.NormalSlaDays = normalSlaDays;
        Audit.Write(db, "Update", "Organizations", o.OrgID,
            $"Updated settings: Currency={currency}, FiscalMonth={fiscalYearStartMonth}, LowWarn={lowBalanceWarnPct:0.##}%, ReqAtt={requireExpenseAttachment}, SLA={normalSlaDays}d");
        db.SaveChanges();
        return o;
    }

    public record AssignmentImpactInfo(int AssignmentID, string CoordinatorName, string ProgramName, int PendingRequests, int DraftOrReturnedRequests);

    public static AssignmentImpactInfo AssignmentRemovalImpact(int assignmentId)
    {
        Guard.Require(Permission.AssignCoordinators);
        using var db = Db.Open();
        var a = db.ProgramCoordinators.AsNoTracking().Include(x => x.User).Include(x => x.Program)
            .FirstOrDefault(x => x.AssignmentID == assignmentId) ?? throw new BusinessException("Assignment not found.");
        Guard.SameOrg(a.OrgID);
        int pend = db.ExpenseRequests.Count(r => r.ProgramID == a.ProgramID && r.RequestedBy == a.UserID && (r.Status == "Pending" || r.Status == "Partially Approved"));
        int drafts = db.ExpenseRequests.Count(r => r.ProgramID == a.ProgramID && r.RequestedBy == a.UserID && (r.Status == "Draft" || r.Status == "Returned"));
        return new AssignmentImpactInfo(a.AssignmentID, a.User?.FullName ?? "-", a.Program?.ProgramName ?? "-", pend, drafts);
    }

    public record PlatformHealthInfo(bool CloudConnected, int FailedSyncOrgs, int PendingSyncCount, int UnresolvedConflicts,
        string LastBackupText, int FailedBackups, int SchemaVersion, string AppVersion);

    public static PlatformHealthInfo PlatformHealthSummary()
    {
        Guard.Require(Permission.ViewAuditLogs);
        var cs = ConnectivityService.Current;
        using var db = Db.Unfiltered();
        int pending = db.SyncQueue.Count(q => q.SyncStatus != "Synced");
        int failedOrgs = db.SyncLogs.AsNoTracking().Where(s => s.Result == "Failed" && s.OrgID != null).Select(s => s.OrgID!.Value).Distinct().Count();
        int failedBackups = db.BackupHistory.Count(b => !b.Succeeded);
        var lastBackup = db.BackupHistory.AsNoTracking().Where(b => b.Succeeded).OrderByDescending(b => b.BackupID).FirstOrDefault();
        string lastBackupText = lastBackup != null ? $"{Fmt.DateTime(lastBackup.CreatedAt)} ({lastBackup.FileName})" : "No verified backup logged yet";
        return new PlatformHealthInfo(cs.IsOnline, failedOrgs, Math.Max(pending, cs.PendingCount), SyncService.LastConflicts().Count,
            lastBackupText, failedBackups, SchemaInfo.CurrentSchemaVersion, SchemaInfo.AppVersion);
    }

    public static Organization UpdateOrgProfile(string orgName, string? address, string? contactNo)
    {
        Guard.Require(Permission.ManageOrgProfile);
        var id = Guard.Org();
        orgName = (orgName ?? "").Trim();
        if (orgName.Length < 3) throw new BusinessException("Organization name is required (at least 3 characters).");
        if (!string.IsNullOrWhiteSpace(contactNo) && !System.Text.RegularExpressions.Regex.IsMatch(contactNo.Trim(), @"^[0-9+\-\s()]{7,20}$"))
            throw new BusinessException("Contact number may contain digits, spaces, +, - and parentheses only.");

        using var db = Db.Unfiltered();
        var lower = orgName.ToLower();
        if (db.Organizations.Any(o => o.OrgName.ToLower() == lower && o.OrgID != id))
            throw new BusinessException("Another NGO already uses that organization name.");

        var org = db.Organizations.Find(id) ?? throw new BusinessException("Organization not found.");
        var oldVal = $"{org.OrgName} | {org.Address ?? "-"} | {org.ContactNo ?? "-"}";
        org.OrgName = orgName;
        org.Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        org.ContactNo = string.IsNullOrWhiteSpace(contactNo) ? null : contactNo.Trim();
        Audit.WriteChange(db, "Update", "Organizations", org.OrgID, "Updated NGO profile", oldVal, $"{org.OrgName} | {org.Address ?? "-"} | {org.ContactNo ?? "-"}");
        db.SaveChanges();
        Session.RenameOrg(org.OrgName);
        return org;
    }

    // ---- Expense categories ----
    public static List<ExpenseCategory> Categories(bool activeOnly = false)
    {
        Guard.Org();
        using var db = Db.Open();
        var q = db.ExpenseCategories.AsNoTracking();
        if (activeOnly) q = q.Where(c => c.Status == "Active");
        return q.OrderBy(c => c.CategoryName).ToList();
    }

    public static void SaveCategory(int? id, string name, string? description = null)
    {
        Guard.Require(Permission.ManageCategories);
        var org = Guard.Org();
        name = name.Trim();
        description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (name.Length < 2) throw new BusinessException("Category name is required.");
        if (description is { Length: > 250 }) throw new BusinessException("Category description must be 250 characters or fewer.");

        using var db = Db.Open();
        var lower = name.ToLower();
        if (db.ExpenseCategories.Any(c => c.CategoryName.ToLower() == lower && c.CategoryID != (id ?? 0)))
            throw new BusinessException("This category already exists.");
        if (id is int cid)
        {
            var c = db.ExpenseCategories.Find(cid) ?? throw new BusinessException("Category not found.");
            Guard.SameOrg(c.OrgID);
            Audit.WriteChange(db, "Update", "ExpenseCategories", c.CategoryID, "Updated expense category", c.CategoryName, name);
            c.CategoryName = name;
            c.Description = description;
        }
        else
        {
            var c = new ExpenseCategory { OrgID = org, CategoryName = name, Description = description };
            db.ExpenseCategories.Add(c);
            db.SaveChanges();
            Audit.Write(db, "Create", "ExpenseCategories", c.CategoryID, $"Created category '{name}'");
        }
        db.SaveChanges();
    }

    public static void SetCategoryStatus(int id, string status)
    {
        Guard.Require(Permission.ManageCategories);
        using var db = Db.Open();
        var c = db.ExpenseCategories.Find(id) ?? throw new BusinessException("Category not found.");
        Guard.SameOrg(c.OrgID);
        Audit.WriteChange(db, "Update", "ExpenseCategories", c.CategoryID, $"Category '{c.CategoryName}' status", c.Status, status);
        c.Status = status;
        db.SaveChanges();
    }

    // ---- Program coordinator assignment (UC-10) ----
    public record AssignmentRow(int AssignmentID, string ProgramCode, string ProgramName, string Coordinator, string UserName, string AssignedBy, DateTime DateAssigned, string Status)
    {
        public bool IsActive => Status == "Active";
        public string DateText => Fmt.Date(DateAssigned);
    }

    public static List<AssignmentRow> Assignments()
    {
        Guard.Require(Permission.AssignCoordinators);
        using var db = Db.Open();
        return db.ProgramCoordinators.AsNoTracking().Include(a => a.Program).Include(a => a.User).Include(a => a.AssignedByUser)
            .OrderByDescending(a => a.Status == "Active").ThenBy(a => a.Program!.ProgramName).ToList()
            .Select(a => new AssignmentRow(a.AssignmentID, a.Program!.ProgramCode, a.Program.ProgramName, a.User!.FullName, a.User.UserName,
                a.AssignedByUser?.FullName ?? "-", a.DateAssigned, a.Status)).ToList();
    }

    public static List<User> Coordinators()
    {
        Guard.Require(Permission.AssignCoordinators);
        using var db = Db.Open();
        return db.Users.AsNoTracking().Where(u => u.RoleID == Roles.ProgramCoordinator && u.Status == "Active").OrderBy(u => u.FullName).ToList();
    }

    public static void Assign(int programId, int userId)
    {
        Guard.Require(Permission.AssignCoordinators);
        var org = Guard.Org();
        using var db = Db.Open();
        var p = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        var u = db.Users.Find(userId) ?? throw new BusinessException("User not found.");
        Guard.SameOrg(p.OrgID);
        if (u.OrgID != org) throw new UnauthorizedAccessException("User belongs to another NGO.");
        if (u.RoleID != Roles.ProgramCoordinator) throw new BusinessException("Only a user with the Program Coordinator role can be assigned to a program.");
        if (u.Status != "Active") throw new BusinessException("The coordinator account is not active.");
        if (p.Status != "Active") throw new BusinessException("Cannot assign to a Closed program.");
        if (db.ProgramCoordinators.Any(a => a.ProgramID == programId && a.UserID == userId && a.Status == "Active"))
            throw new BusinessException($"{u.FullName} is already assigned to {p.ProgramName}.");
        var a = new ProgramCoordinator { OrgID = org, ProgramID = programId, UserID = userId, AssignedBy = Session.UserID, DateAssigned = DateTime.Today };
        db.ProgramCoordinators.Add(a);
        db.SaveChanges();
        Audit.Write(db, "Create", "ProgramCoordinators", a.AssignmentID, $"Assigned {u.FullName} to {p.ProgramCode} {p.ProgramName}");
        db.SaveChanges();
    }

    public static void AssignMultiple(IReadOnlyCollection<int> programIds, int userId)
    {
        Guard.Require(Permission.AssignCoordinators);
        if (programIds.Count == 0) throw new BusinessException("Select at least one active program.");
        int added = 0;
        foreach (var pid in programIds)
        {
            try { Assign(pid, userId); added++; }
            catch (BusinessException ex) when (ex.Message.Contains("already assigned")) { /* skip existing */ }
        }
        if (added == 0) throw new BusinessException("Selected coordinator is already assigned to all chosen programs.");
    }

    public static int PendingRequestCountForAssignment(int assignmentId)
    {
        Guard.Require(Permission.AssignCoordinators);
        using var db = Db.Open();
        var a = db.ProgramCoordinators.AsNoTracking().FirstOrDefault(x => x.AssignmentID == assignmentId);
        if (a == null) return 0;
        return db.ExpenseRequests.Count(r => r.ProgramID == a.ProgramID && r.RequestedBy == a.UserID &&
            (r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Draft" || r.Status == "Returned"));
    }

    public static void RemoveAssignment(int assignmentId, string? decisionNote = null)
    {
        Guard.Require(Permission.AssignCoordinators);
        using var db = Db.Open();
        var a = db.ProgramCoordinators.Include(x => x.User).Include(x => x.Program).FirstOrDefault(x => x.AssignmentID == assignmentId)
                ?? throw new BusinessException("Assignment not found.");
        Guard.SameOrg(a.OrgID);
        int pendingCount = db.ExpenseRequests.Count(r => r.ProgramID == a.ProgramID && r.RequestedBy == a.UserID &&
            (r.Status == "Pending" || r.Status == "Partially Approved" || r.Status == "Draft" || r.Status == "Returned"));
        if (pendingCount > 0 && string.IsNullOrWhiteSpace(decisionNote))
            throw new BusinessException($"Coordinator still has {pendingCount} open/draft request(s) for {a.Program!.ProgramName}. Please provide a handling decision note.");

        a.Status = "Removed";
        Audit.WriteChange(db, "Update", "ProgramCoordinators", a.AssignmentID,
            $"Removed {a.User!.FullName} from {a.Program!.ProgramName}{(pendingCount > 0 ? $" ({pendingCount} open/draft retained)" : "")}",
            "Active", "Removed", decisionNote);
        db.SaveChanges();
    }

    // ---- Logs (UC-07, UC-13, UC-14) ----
    public record AuditRow(int LogID, DateTime LogDate, string Org, string User, string Action, string TableName, int? RecordID, string Details)
    {
        public string DateText => Fmt.DateTime(LogDate);
    }

    public static List<AuditRow> AuditLogs(DateTime? from = null, DateTime? to = null, string? action = null,
        string? search = null, int take = 500, int? orgFilterId = null, bool failedLoginsOnly = false)
    {
        Guard.Require(Permission.ViewAuditLogs);
        using var db = Db.Open();
        var q = db.AuditLogs.AsNoTracking().Include(a => a.User).Include(a => a.Organization).AsQueryable();
        if (Session.RoleID == Roles.SuperAdmin && orgFilterId is int oid && oid > 0)
            q = q.Where(a => a.OrgID == oid);
        if (from is DateTime f) q = q.Where(a => a.LogDate >= f.Date);
        if (to is DateTime t) { var end = t.Date.AddDays(1); q = q.Where(a => a.LogDate < end); }
        if (!string.IsNullOrEmpty(action) && action != "All actions") q = q.Where(a => a.Action == action);
        if (failedLoginsOnly)
            q = q.Where(a => a.Action == "Login" && a.Details != null &&
                             (a.Details.Contains("Failed login") || a.Details.Contains("Account locked")));
        var list = q.OrderByDescending(a => a.LogID).Take(take * 2).ToList()
            .Select(a => new AuditRow(a.LogID, a.LogDate, a.Organization?.OrgName ?? "System", a.User?.FullName ?? "-", a.Action, a.TableName, a.RecordID, a.Details ?? "")).ToList();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            list = list.Where(r => r.Details.ToLower().Contains(s) || r.User.ToLower().Contains(s) || r.TableName.ToLower().Contains(s) || r.Org.ToLower().Contains(s)).ToList();
        }
        return list.Take(take).ToList();
    }

    public record SecurityMonitorSummary(int FailedLogins7d, int LockedAccounts, int SuspendedOrInactiveOrgs, List<AuditRow> RecentFailedLogins);

    public static SecurityMonitorSummary SuspiciousSecuritySummary(int days = 7)
    {
        Guard.Require(Permission.ViewAuditLogs);
        var cutoff = DateTime.Today.AddDays(-days);
        var failed = AuditLogs(from: cutoff, failedLoginsOnly: true, take: 25);
        using var db = Db.Open();
        int lockedUsers = Session.RoleID == Roles.SuperAdmin
            ? db.Users.Count(u => u.RoleID == Roles.Administrator && u.Status == "Locked")
            : db.Users.Count(u => u.RoleID > Roles.Administrator && u.Status == "Locked");
        int inactiveOrgs = Session.RoleID == Roles.SuperAdmin
            ? db.Organizations.Count(o => o.Status != "Active")
            : 0;
        return new SecurityMonitorSummary(failed.Count, lockedUsers, inactiveOrgs, failed);
    }

    public record SyncRow(int SyncID, DateTime SyncDate, string Org, string StartedBy, int RecordsPushed, int RecordsPulled, string Result, string Message)
    {
        public string DateText => Fmt.DateTime(SyncDate);
    }

    public static List<SyncRow> SyncLogs(int take = 200)
    {
        Guard.Require(Permission.RunSync);
        using var db = Db.Open();
        return db.SyncLogs.AsNoTracking().Include(s => s.StartedByUser).Include(s => s.Organization)
            .OrderByDescending(s => s.SyncID).Take(take).ToList()
            .Select(s => new SyncRow(s.SyncID, s.SyncDate, s.Organization?.OrgName ?? "All NGOs", s.StartedByUser?.FullName ?? "System (auto)",
                s.RecordsPushed, s.RecordsPulled, s.Result, s.Message ?? "")).ToList();
    }
}
