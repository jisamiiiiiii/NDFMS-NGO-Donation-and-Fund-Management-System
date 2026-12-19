using Microsoft.EntityFrameworkCore;
using NDFMS.Data;
using NDFMS.Models;
using System.Text.RegularExpressions;

namespace NDFMS.Services;

// =====================================================================================
//  DONOR MANAGEMENT (UC-16)
// =====================================================================================
public static class DonorService
{
    public record DonorRow(int DonorID, string DonorType, string DonorName, string ContactNo, string Email, string Address, string Status,
        int DonationCount = 0, decimal TotalDonated = 0m, string LoyaltyTag = "New", string SyncStatus = "Synced")
    {
        public bool IsAnonymous => DonorType == "Anonymous";
        public bool IsActive => Status == "Active";
        public bool CanEdit => !IsAnonymous;
        public string TotalDonatedText => Fmt.Peso(TotalDonated);
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public static List<DonorRow> List(bool includeInactive = true, string? search = null)
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        var donations = db.Donations.AsNoTracking()
            .Where(d => d.Status == "Recorded")
            .Select(d => new { d.DonorID, d.Amount, d.DonationDate })
            .ToList();

        var stats = donations.GroupBy(d => d.DonorID).ToDictionary(
            g => g.Key,
            g => (Count: g.Count(), Sum: g.Sum(x => x.Amount), Last: g.Max(x => x.DonationDate)));
        var totals = stats.Values.Select(v => v.Sum).OrderByDescending(v => v).ToList();
        decimal majorThreshold = totals.Count > 0 ? totals[Math.Max(0, totals.Count / 5)] : decimal.MaxValue;

        var q = db.Donors.AsNoTracking().AsQueryable();
        if (!includeInactive) q = q.Where(d => d.Status == "Active");
        var list = q.OrderByDescending(d => d.DonorType == "Anonymous").ThenBy(d => d.DonorName).ToList()
            .Select(d =>
            {
                stats.TryGetValue(d.DonorID, out var st);
                string tag = d.DonorType == "Anonymous" ? "System"
                    : st.Count == 0 ? "No Gifts Yet"
                    : (DateTime.Today - st.Last).Days > 60 ? "Follow-Up (60d+)"
                    : st.Sum >= majorThreshold && majorThreshold > 0 ? "Major Contributor"
                    : st.Count >= 3 ? "Repeat Donor"
                    : "Active Donor";
                return new DonorRow(d.DonorID, d.DonorType, d.DonorName, d.ContactNo ?? "-", d.Email ?? "-", d.Address ?? "-",
                    d.Status, st.Count, st.Sum, tag, d.SyncStatus);
            }).ToList();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            list = list.Where(d => d.DonorName.ToLower().Contains(s) || d.DonorType.ToLower().Contains(s) ||
                                   d.Email.ToLower().Contains(s) || d.LoyaltyTag.ToLower().Contains(s)).ToList();
        }
        return list;
    }

    public static Donor GetById(int donorId)
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        var d = db.Donors.AsNoTracking().FirstOrDefault(x => x.DonorID == donorId) ?? throw new BusinessException("Donor not found.");
        Guard.SameOrg(d.OrgID);
        return d;
    }

    public record DonorProfileDetail(DonorRow Summary, decimal RestrictedTotal, decimal GeneralTotal, int VoidedCount,
        DateTime? FirstGiftDate, DateTime? LastGiftDate, List<DonationService.DonationRow> Gifts);

    public static List<DonorRow> FindPotentialDuplicates(string donorName, string? contactNo, string? email, int? excludeDonorId = null)
    {
        Guard.Require(Permission.ViewDonors);
        var cleanName = (donorName ?? "").Trim().ToLower();
        var cleanPhone = Regex.Replace(contactNo ?? "", @"[^0-9]", "");
        var cleanEmail = (email ?? "").Trim().ToLower();
        if (cleanName.Length < 3 && cleanPhone.Length < 7 && cleanEmail.Length < 5) return [];

        return List(includeInactive: true)
            .Where(d => !d.IsAnonymous && d.DonorID != (excludeDonorId ?? 0))
            .Where(d =>
            {
                var dn = d.DonorName.ToLower();
                bool nameSim = cleanName.Length >= 4 && (dn.Contains(cleanName) || cleanName.Contains(dn) ||
                    dn.Split(' ', StringSplitOptions.RemoveEmptyEntries).Intersect(cleanName.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Count() >= 2);
                var dp = Regex.Replace(d.ContactNo ?? "", @"[^0-9]", "");
                bool phoneMatch = cleanPhone.Length >= 7 && dp == cleanPhone;
                bool emailMatch = cleanEmail.Length >= 5 && string.Equals(d.Email, cleanEmail, StringComparison.OrdinalIgnoreCase);
                return nameSim || phoneMatch || emailMatch;
            }).ToList();
    }

    public static DonorProfileDetail GetProfile(int donorId)
    {
        Guard.Require(Permission.ViewDonors);
        var row = List(includeInactive: true).FirstOrDefault(d => d.DonorID == donorId)
            ?? throw new BusinessException("Donor not found.");
        if (row.IsAnonymous)
            row = row with { ContactNo = "Protected (Anonymous)", Email = "Protected (Anonymous)", Address = "Protected (Anonymous)" };

        var allGifts = DonationService.List().Where(g => g.DonorID == donorId).ToList();
        var rec = allGifts.Where(g => g.Status == "Recorded").ToList();
        return new DonorProfileDetail(
            row,
            rec.Where(g => g.Classification == "Restricted").Sum(g => g.Amount),
            rec.Where(g => g.Classification == "General").Sum(g => g.Amount),
            allGifts.Count(g => g.IsVoided),
            rec.Count > 0 ? rec.Min(g => g.DonationDate) : null,
            rec.Count > 0 ? rec.Max(g => g.DonationDate) : null,
            allGifts);
    }

    public static void MergeDonors(int keepDonorId, int duplicateDonorId, string reason)
    {
        Guard.Require(Permission.ManageDonors);
        reason = (reason ?? "").Trim();
        if (keepDonorId == duplicateDonorId) throw new BusinessException("Select two distinct donors to merge.");
        if (reason.Length < 3) throw new BusinessException("Please enter a reason for merging duplicate donor records.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var keep = db.Donors.Find(keepDonorId) ?? throw new BusinessException("Primary donor record not found.");
        var dup = db.Donors.Find(duplicateDonorId) ?? throw new BusinessException("Duplicate donor record not found.");
        Guard.SameOrg(keep.OrgID);
        Guard.SameOrg(dup.OrgID);
        if (keep.DonorType == "Anonymous" || dup.DonorType == "Anonymous")
            throw new BusinessException("The system Anonymous Donor cannot be merged.");

        var donations = db.Donations.Where(d => d.DonorID == duplicateDonorId).ToList();
        foreach (var d in donations) d.DonorID = keepDonorId;
        dup.Status = "Inactive";
        Audit.WriteChange(db, "Update", "Donors", keepDonorId,
            $"Merged donor '{dup.DonorName}' ({donations.Count} donation(s)) into '{keep.DonorName}'",
            $"Donor #{duplicateDonorId}", $"Donor #{keepDonorId}", reason);
        db.SaveChanges();
        tx.Commit();
    }

    public static Donor Save(int? donorId, string donorType, string donorName, string? contactNo, string? email, string? address)
    {
        Guard.Require(Permission.ManageDonors);
        var org = Guard.Org();
        donorName = donorName.Trim();
        if (donorType is not ("Individual" or "Organization"))
            throw new BusinessException("Donor type must be Individual or Organization.");
        if (donorName.Length < 2) throw new BusinessException("Donor name is required (at least 2 characters).");
        if (!string.IsNullOrWhiteSpace(contactNo) && !Regex.IsMatch(contactNo.Trim(), @"^[0-9+\-\s()]{7,20}$"))
            throw new BusinessException("Contact number may contain digits, spaces, +, - and parentheses only (7–20 chars).");
        if (!string.IsNullOrWhiteSpace(email) && !Regex.IsMatch(email.Trim(), @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            throw new BusinessException("Please enter a valid email address.");

        using var db = Db.Open();
        var lower = donorName.ToLower();
        if (lower == "anonymous donor")
            throw new BusinessException("'Anonymous Donor' is reserved and already seeded for your NGO.");
        if (db.Donors.Any(d => d.DonorName.ToLower() == lower && d.DonorID != (donorId ?? 0)))
            throw new BusinessException("A donor with this name already exists.");

        if (donorId is int id)
        {
            var d = db.Donors.Find(id) ?? throw new BusinessException("Donor not found.");
            Guard.SameOrg(d.OrgID);
            if (d.DonorType == "Anonymous") throw new BusinessException("The seeded Anonymous Donor cannot be modified.");
            var old = $"{d.DonorType}: {d.DonorName}";
            d.DonorType = donorType;
            d.DonorName = donorName;
            d.ContactNo = string.IsNullOrWhiteSpace(contactNo) ? null : contactNo.Trim();
            d.Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
            d.Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
            Audit.Write(db, "Update", "Donors", d.DonorID, $"{old} -> {donorType}: {donorName}");
            db.SaveChanges();
            return d;
        }

        var nd = new Donor
        {
            OrgID = org,
            DonorType = donorType,
            DonorName = donorName,
            ContactNo = string.IsNullOrWhiteSpace(contactNo) ? null : contactNo.Trim(),
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            Status = "Active"
        };
        db.Donors.Add(nd);
        db.SaveChanges();
        Audit.Write(db, "Create", "Donors", nd.DonorID, $"Created {donorType} donor '{donorName}'");
        db.SaveChanges();
        return nd;
    }

    public static void SetStatus(int donorId, string status)
    {
        Guard.Require(Permission.ManageDonors);
        if (status is not ("Active" or "Inactive")) throw new BusinessException("Invalid donor status.");
        using var db = Db.Open();
        var d = db.Donors.Find(donorId) ?? throw new BusinessException("Donor not found.");
        Guard.SameOrg(d.OrgID);
        if (d.DonorType == "Anonymous") throw new BusinessException("The seeded Anonymous Donor cannot be deactivated.");
        if (d.Status == status) return;
        Audit.Write(db, "Update", "Donors", d.DonorID, $"Donor '{d.DonorName}' status {d.Status} -> {status}");
        d.Status = status;
        db.SaveChanges();
    }
}

// =====================================================================================
//  PROGRAM & BALANCE MANAGEMENT (UC-20, UC-25, UC-33, UC-37)
// =====================================================================================
public static class ProgramService
{
    public record ProgramRow(int ProgramID, string ProgramCode, string ProgramName, string Description, DateTime StartDate, DateTime? EndDate,
        string Status, decimal Allocated, decimal Disbursed, decimal Committed, decimal Pending, string SyncStatus = "Synced")
    {
        public decimal FundBalance => Allocated - Disbursed;
        public decimal AvailableBalance => FundBalance - Committed;
        public decimal RemainingPercent => Allocated > 0 ? Math.Round(AvailableBalance / Allocated * 100m, 1) : 0m;
        public double UtilizationPercent => Allocated > 0 ? (double)Math.Min(100m, Math.Max(0m, Math.Round((Disbursed + Committed) / Allocated * 100m, 1))) : 0d;
        public bool IsLowBalance => IsActive && Allocated > 0 && AvailableBalance < Allocated * 0.15m;
        public bool IsPastEndDate => IsActive && EndDate is DateTime ed && ed.Date < DateTime.Today;
        public string HealthText => !IsActive ? "Closed" : Allocated == 0 ? "No Funds" : IsLowBalance ? $"Low ({RemainingPercent:0.#}%)" : $"{RemainingPercent:0.#}% Left";
        public int? RunwayDays
        {
            get
            {
                if (!IsActive || Disbursed <= 0 || AvailableBalance <= 0) return null;
                int elapsed = Math.Max(7, (DateTime.Today - StartDate.Date).Days);
                decimal dailyRate = Disbursed / elapsed;
                return dailyRate > 0 ? (int)Math.Round(AvailableBalance / dailyRate) : null;
            }
        }
        public string RunwayText => !IsActive ? "-" : AvailableBalance <= 0 ? "Depleted" : RunwayDays is int d ? (d > 365 ? "1+ yr" : $"~{d}d left") : "No spend yet";
        public string StartDateText => Fmt.Date(StartDate);
        public string EndDateText => EndDate is DateTime e ? Fmt.Date(e) : "Ongoing";
        public string AllocatedText => Fmt.Peso(Allocated);
        public string DisbursedText => Fmt.Peso(Disbursed);
        public string FundBalanceText => Fmt.Peso(FundBalance);
        public string CommittedText => Fmt.Peso(Committed);
        public string AvailableText => Fmt.Peso(AvailableBalance);
        public bool IsActive => Status == "Active";
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public static List<Models.Program> List(bool activeOnly = false)
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        var q = db.Programs.AsNoTracking().AsQueryable();
        if (activeOnly) q = q.Where(p => p.Status == "Active");
        return q.OrderBy(p => p.ProgramName).ToList();
    }

    public static List<ProgramBalance> BalancesForCurrentUser()
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        if (Session.RoleID == Roles.ProgramCoordinator)
        {
            var assignedIds = db.ProgramCoordinators.AsNoTracking()
                .Where(pc => pc.UserID == Session.UserID && pc.Status == "Active")
                .Select(pc => pc.ProgramID).ToList();
            return Funds.Balances(db, assignedIds).Where(b => b.Program.Status == "Active").ToList();
        }
        return Funds.Balances(db);
    }

    public static List<ProgramRow> ListWithBalances(bool activeOnly = false)
    {
        return BalancesForCurrentUser()
            .Where(b => !activeOnly || b.Program.Status == "Active")
            .Select(b => new ProgramRow(
                b.Program.ProgramID, b.Program.ProgramCode, b.Program.ProgramName, b.Program.Description ?? "-",
                b.Program.StartDate, b.Program.EndDate, b.Program.Status,
                b.Allocated, b.Disbursed, b.Committed, b.Pending, b.Program.SyncStatus))
            .ToList();
    }

    public static string SuggestCode(string programName)
    {
        Guard.Role(Roles.FinanceOfficer);
        var clean = new string((programName ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Trim();
        var word = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "PROG";
        var prefix = word.ToUpperInvariant();
        if (prefix.Length > 6) prefix = prefix[..6];
        if (prefix.Length < 2) prefix = "PROG";

        using var db = Db.Open();
        var existing = db.Programs.AsNoTracking().Select(p => p.ProgramCode.ToUpper()).ToHashSet();
        int nextNum = existing.Count + 1;
        for (int i = 0; i < 99; i++)
        {
            var candidate = $"{prefix}-{nextNum + i:00}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{prefix}-{DateTime.Now:HHmm}";
    }

    public static Models.Program GetById(int programId)
    {
        Guard.Role(Roles.FinanceOfficer, Roles.Administrator, Roles.ApprovingOfficer);
        using var db = Db.Open();
        var p = db.Programs.AsNoTracking().FirstOrDefault(x => x.ProgramID == programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(p.OrgID);
        return p;
    }

    public static Models.Program Save(int? programId, string code, string name, string? description, DateTime startDate, DateTime? endDate)
    {
        Guard.Require(Permission.ManagePrograms);
        var org = Guard.Org();
        code = code.Trim().ToUpperInvariant();
        name = name.Trim();
        if (code.Length < 2) throw new BusinessException("Program code is required (at least 2 characters).");
        if (name.Length < 3) throw new BusinessException("Program name is required (at least 3 characters).");
        if (endDate is DateTime ed && ed.Date < startDate.Date)
            throw new BusinessException("End date cannot be earlier than start date.");

        using var db = Db.Open();
        var lowerCode = code.ToLower();
        if (db.Programs.Any(p => p.ProgramCode.ToLower() == lowerCode && p.ProgramID != (programId ?? 0)))
            throw new BusinessException($"Program code '{code}' already exists in this NGO.");

        if (programId is int id)
        {
            var p = db.Programs.Find(id) ?? throw new BusinessException("Program not found.");
            Guard.SameOrg(p.OrgID);
            var old = $"{p.ProgramCode} {p.ProgramName}";
            p.ProgramCode = code;
            p.ProgramName = name;
            p.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            p.StartDate = startDate.Date;
            p.EndDate = endDate?.Date;
            Audit.Write(db, "Update", "Programs", p.ProgramID, $"{old} -> {code} {name}");
            db.SaveChanges();
            return p;
        }

        var np = new Models.Program
        {
            OrgID = org,
            ProgramCode = code,
            ProgramName = name,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            StartDate = startDate.Date,
            EndDate = endDate?.Date,
            Status = "Active"
        };
        db.Programs.Add(np);
        db.SaveChanges();
        Audit.Write(db, "Create", "Programs", np.ProgramID, $"Created program '{code} - {name}'");
        db.SaveChanges();
        return np;
    }

    public record PreClosureSnapshot(int ProgramID, string ProgramCode, string ProgramName, decimal Allocated,
        decimal Disbursed, decimal LiquidationReturned, decimal FundBalance, decimal Committed, decimal Available,
        int OpenRequests, int UnliquidatedCount, List<string> Blockers);

    public static PreClosureSnapshot GetPreClosureSnapshot(int programId)
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        var bal = Funds.Balance(db, programId);
        var blockers = EvaluateClosureBlockers(db, programId, out int openCount, out int unliqCount);
        return new PreClosureSnapshot(
            bal.Program.ProgramID, bal.Program.ProgramCode, bal.Program.ProgramName,
            bal.Allocated, bal.Disbursed, bal.ReturnedFromLiquidation, bal.FundBalance, bal.Committed, bal.Available,
            openCount, unliqCount, blockers);
    }

    public static List<AdminService.AuditRow> GetLifecycleHistory(int programId)
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        var prog = db.Programs.AsNoTracking().FirstOrDefault(p => p.ProgramID == programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(prog.OrgID);
        return db.AuditLogs.AsNoTracking().Include(a => a.User).Include(a => a.Organization)
            .Where(a => (a.TableName == "Programs" && a.RecordID == programId) ||
                        (a.Details != null && (a.Details.Contains(prog.ProgramCode) || a.Details.Contains(prog.ProgramName))))
            .OrderByDescending(a => a.LogID).Take(40).ToList()
            .Select(a => new AdminService.AuditRow(a.LogID, a.LogDate, a.Organization?.OrgName ?? "System", a.User?.FullName ?? "-",
                a.Action, a.TableName, a.RecordID, a.Details ?? "")).ToList();
    }

    public static List<string> GetClosureBlockers(int programId)
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        return EvaluateClosureBlockers(db, programId, out _, out _);
    }

    static List<string> EvaluateClosureBlockers(AppDbContext db, int programId, out int openRequests, out int unliquidated)
    {
        var blockers = new List<string>();
        var bal = Funds.Balance(db, programId);
        if (bal.FundBalance != 0)
            blockers.Add($"Actual Cash Remaining (Fund Balance) must be ₱0.00 (currently {Fmt.Peso(bal.FundBalance)}).");
        if (bal.Available != 0)
            blockers.Add($"Available Balance must be ₱0.00 (currently {Fmt.Peso(bal.Available)}).");
        if (bal.Committed > 0)
            blockers.Add($"Approved/partially disbursed commitments still unpaid: {Fmt.Peso(bal.Committed)}.");

        var reqs = db.ExpenseRequests.AsNoTracking().Where(r => r.ProgramID == programId)
            .Select(r => new { r.RequestID, r.Status }).ToList();
        int drafts = reqs.Count(r => r.Status is "Draft" or "Returned");
        int pending = reqs.Count(r => r.Status == "Pending");
        int partial = reqs.Count(r => r.Status == "Partially Approved");
        int approved = reqs.Count(r => r.Status == "Approved" || r.Status == "Partially Disbursed");
        openRequests = drafts + pending + partial + approved;

        var disbursedReqIds = reqs.Where(r => r.Status == "Disbursed").Select(r => r.RequestID).ToList();
        var verifiedLiqIds = db.ExpenseLiquidations.AsNoTracking()
            .Where(l => disbursedReqIds.Contains(l.RequestID) && l.Status == "Verified")
            .Select(l => l.RequestID).ToHashSet();
        unliquidated = disbursedReqIds.Count(id => !verifiedLiqIds.Contains(id));

        if (drafts > 0) blockers.Add($"{drafts} Draft/Returned request(s) still open — submit or cancel them first.");
        if (pending > 0) blockers.Add($"{pending} Pending request(s) awaiting review.");
        if (partial > 0) blockers.Add($"{partial} Partially Approved request(s) awaiting final decision.");
        if (approved > 0) blockers.Add($"{approved} Approved / Partially Disbursed request(s) awaiting full disbursement.");
        if (unliquidated > 0) blockers.Add($"{unliquidated} Disbursed request(s) have not yet completed Verified expense liquidation.");
        return blockers;
    }

    /// <summary>A program can be closed only when balances = 0, zero open obligations remain, and all disbursements are liquidated.</summary>
    public static void SetStatus(int programId, string status)
    {
        Guard.Require(Permission.ManagePrograms);
        if (status is not ("Active" or "Closed")) throw new BusinessException("Invalid program status.");
        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var p = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(p.OrgID);
        if (p.Status == status) return;

        if (status == "Closed")
        {
            var blockers = EvaluateClosureBlockers(db, programId, out _, out _);
            if (blockers.Count > 0)
                throw new BusinessException("Cannot Close Program — Unmet Requirements:\n• " + string.Join("\n• ", blockers));
        }

        Audit.WriteChange(db, "Update", "Programs", p.ProgramID, $"Program '{p.ProgramCode}' status", p.Status, status);
        p.Status = status;
        db.SaveChanges();
        tx.Commit();
    }
}

// =====================================================================================
//  DONATION MANAGEMENT (UC-17, UC-18, UC-19, UC-21)
// =====================================================================================
public static class DonationService
{
    public record DonationRow(int DonationID, string ReferenceNo, DateTime DonationDate, int DonorID, string DonorName,
        decimal Amount, string Classification, int? DesignatedProgramID, string DesignatedProgramName,
        decimal Unallocated, string Status, string VoidReason, string Remarks, string RecordedByName, Guid GlobalID, string SyncStatus = "Synced")
    {
        public string DateText => Fmt.Date(DonationDate);
        public string AmountText => Fmt.Peso(Amount);
        public string UnallocatedText => Classification == "Restricted" ? "-" : Fmt.Peso(Unallocated);
        public string SealCode => Fmt.Seal(GlobalID);
        public bool CanVoid => Status == "Recorded";
        public bool IsVoided => Status == "Voided";
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public static int? LastRestrictedProgramForDonor(int donorId)
    {
        Guard.Require(Permission.RecordDonations);
        using var db = Db.Open();
        return db.Donations.AsNoTracking()
            .Where(d => d.DonorID == donorId && d.Classification == "Restricted" && d.DesignatedProgramID != null && d.Status == "Recorded")
            .OrderByDescending(d => d.DonationDate).ThenByDescending(d => d.DonationID)
            .Select(d => d.DesignatedProgramID)
            .FirstOrDefault();
    }

    public static string NextRefNo()
    {
        Guard.Require(Permission.RecordDonations);
        using var db = Db.Open();
        return RefNo.Next(db.Donations.AsNoTracking().Select(d => d.ReferenceNo).ToList(), "DN");
    }

    public static List<DonationRow> List(DateTime? from = null, DateTime? to = null, string? classification = null,
        int? programId = null, string? status = null, string? search = null)
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        var unalloc = Funds.UnallocatedAll(db);
        var q = db.Donations.AsNoTracking()
            .Include(d => d.Donor)
            .Include(d => d.DesignatedProgram)
            .Include(d => d.RecordedByUser)
            .AsQueryable();

        if (from is DateTime f) q = q.Where(d => d.DonationDate >= f.Date);
        if (to is DateTime t) q = q.Where(d => d.DonationDate <= t.Date);
        if (!string.IsNullOrEmpty(classification) && classification != "All") q = q.Where(d => d.Classification == classification);
        if (programId is int pid && pid > 0) q = q.Where(d => d.DesignatedProgramID == pid);
        if (!string.IsNullOrEmpty(status) && status != "All") q = q.Where(d => d.Status == status);

        var list = q.OrderByDescending(d => d.DonationDate).ThenByDescending(d => d.DonationID).ToList()
            .Select(d => new DonationRow(
                d.DonationID, d.ReferenceNo, d.DonationDate, d.DonorID, d.Donor?.DonorName ?? "-",
                d.Amount, d.Classification, d.DesignatedProgramID, d.DesignatedProgram?.ProgramName ?? "-",
                d.Classification == "General" ? unalloc.GetValueOrDefault(d.DonationID, 0) : 0,
                d.Status, d.VoidReason ?? "", d.Remarks ?? "", d.RecordedByUser?.FullName ?? "-", d.GlobalID, d.SyncStatus
            )).ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            list = list.Where(r => r.ReferenceNo.ToLower().Contains(s) || r.DonorName.ToLower().Contains(s) ||
                                   r.DesignatedProgramName.ToLower().Contains(s) || r.Remarks.ToLower().Contains(s)).ToList();
        }
        return list;
    }

    /// <summary>UC-17 Record Cash Donation (+ UC-21 Auto-allocation when Restricted).</summary>
    public static Donation Record(int donorId, decimal amount, DateTime donationDate, string classification, int? designatedProgramId, string? remarks)
    {
        Guard.Require(Permission.RecordDonations);
        var org = Guard.Org();
        amount = decimal.Round(amount, 2);
        if (amount <= 0) throw new BusinessException("Donation amount must be greater than zero.");
        if (amount > 9_999_999_999.99m) throw new BusinessException("Amount exceeds the maximum allowed limit.");
        if (donationDate.Date > DateTime.Today) throw new BusinessException("Donation date cannot be in the future.");
        if (classification is not ("Restricted" or "General"))
            throw new BusinessException("Classification must be Restricted or General.");

        using var db = Db.Open();
        var donor = db.Donors.Find(donorId) ?? throw new BusinessException("Selected donor was not found.");
        Guard.SameOrg(donor.OrgID);
        if (donor.Status != "Active") throw new BusinessException("Cannot record a donation for an Inactive donor.");

        Models.Program? prog = null;
        if (classification == "Restricted")
        {
            if (designatedProgramId is not int pid)
                throw new BusinessException("Restricted donations require a designated Active program.");
            prog = db.Programs.Find(pid) ?? throw new BusinessException("Designated program not found.");
            Guard.SameOrg(prog.OrgID);
            if (prog.Status != "Active")
                throw new BusinessException("Cannot designate a Closed program for a Restricted donation.");
        }
        else
        {
            designatedProgramId = null;
        }

        using var tx = db.Database.BeginTransaction();
        var refNo = RefNo.Next(db.Donations.Select(d => d.ReferenceNo).ToList(), "DN");
        var donation = new Donation
        {
            OrgID = org,
            ReferenceNo = refNo,
            DonorID = donorId,
            RecordedBy = Session.UserID,
            Amount = decimal.Round(amount, 2),
            DonationDate = donationDate.Date,
            Classification = classification,
            DesignatedProgramID = designatedProgramId,
            Status = "Recorded",
            Remarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim()
        };
        db.Donations.Add(donation);
        db.SaveChanges();

        if (classification == "Restricted" && prog != null)
        {
            var autoAlloc = new FundAllocation
            {
                OrgID = org,
                DonationID = donation.DonationID,
                ProgramID = prog.ProgramID,
                AllocatedBy = Session.UserID,
                AllocatedAmount = donation.Amount,
                AllocationDate = donationDate.Date,
                AllocationType = "Auto",
                Status = "Active"
            };
            db.FundAllocations.Add(autoAlloc);
            db.SaveChanges();
            Audit.Write(db, "Create", "Donations", donation.DonationID,
                $"Recorded Restricted donation {refNo} ({Fmt.Peso(donation.Amount)}) from '{donor.DonorName}', auto-allocated to '{prog.ProgramName}'");
        }
        else
        {
            Audit.Write(db, "Create", "Donations", donation.DonationID,
                $"Recorded General donation {refNo} ({Fmt.Peso(donation.Amount)}) from '{donor.DonorName}'");
        }
        db.SaveChanges();
        tx.Commit();
        return donation;
    }

    public static List<(string ProgramName, decimal BeforeAvail, decimal AfterAvail)> VoidImpactPreview(int donationId)
    {
        Guard.Require(Permission.VoidDonations);
        using var db = Db.Open();
        var activeAllocs = db.FundAllocations.AsNoTracking().Where(a => a.DonationID == donationId && a.Status == "Active").ToList();
        if (activeAllocs.Count == 0) return [];
        var balances = Funds.Balances(db, activeAllocs.Select(a => a.ProgramID).Distinct()).ToDictionary(b => b.Program.ProgramID);
        return activeAllocs.GroupBy(a => a.ProgramID).Select(g =>
        {
            var bal = balances[g.Key];
            var take = g.Sum(x => x.AllocatedAmount);
            return (bal.Program.ProgramName, bal.Available, bal.Available - take);
        }).ToList();
    }

    /// <summary>UC-19 Void Donation (blocks if any affected program's Available Balance would drop below 0).</summary>
    public static void Void(int donationId, string reason)
    {
        Guard.Require(Permission.VoidDonations);
        reason = (reason ?? "").Trim();
        if (reason.Length < 3) throw new BusinessException("A reason is required to void a donation.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var d = db.Donations.Find(donationId) ?? throw new BusinessException("Donation not found.");
        Guard.SameOrg(d.OrgID);
        if (d.Status == "Voided") throw new BusinessException("This donation is already voided.");

        var activeAllocs = db.FundAllocations.Include(a => a.Program)
            .Where(a => a.DonationID == d.DonationID && a.Status == "Active").ToList();
        if (activeAllocs.Count > 0)
        {
            var closedTarget = activeAllocs.FirstOrDefault(a => a.Program?.Status == "Closed");
            if (closedTarget != null)
                throw new BusinessException($"Cannot Void Donation {d.ReferenceNo}: allocation backs Closed program '{closedTarget.Program?.ProgramName}'. Reopen or adjust the program before voiding.");

            var balances = Funds.Balances(db, activeAllocs.Select(a => a.ProgramID).Distinct()).ToDictionary(b => b.Program.ProgramID);
            foreach (var grp in activeAllocs.GroupBy(a => a.ProgramID))
            {
                var bal = balances[grp.Key];
                var takeBack = grp.Sum(a => a.AllocatedAmount);
                if (bal.Available - takeBack < 0)
                    throw new BusinessException(
                        $"Cannot Void Donation {d.ReferenceNo} — Funds Already Committed or Disbursed\n" +
                        $"• Program: {bal.Program.ProgramName}\n" +
                        $"• Allocation to reverse: {Fmt.Peso(takeBack)}\n" +
                        $"• Current Available Balance: {Fmt.Peso(bal.Available)}\n" +
                        $"• Shortfall: {Fmt.Peso(takeBack - bal.Available)}\n" +
                        "Suggested Action: Reverse unused allocations or cancel unapproved commitments before voiding.");
            }
            foreach (var a in activeAllocs)
            {
                a.Status = "Reversed";
                a.ReverseReason = $"Donation voided: {reason}";
            }
        }

        d.Status = "Voided";
        d.VoidReason = reason;
        Audit.WriteChange(db, "Void", "Donations", d.DonationID,
            $"Voided donation {d.ReferenceNo} ({Fmt.Peso(d.Amount)}); reversed {activeAllocs.Count} allocation(s)",
            "Recorded", "Voided", reason);
        db.SaveChanges();
        tx.Commit();
    }

    /// <summary>Controlled correction workflow: atomically voids a posted donation and records the corrected replacement.</summary>
    public static Donation CorrectByVoidAndRerecord(int originalDonationId, string voidReason, int donorId,
        decimal amount, DateTime donationDate, string classification, int? designatedProgramId, string? remarks)
    {
        Guard.Require(Permission.VoidDonations);
        Guard.Require(Permission.RecordDonations);
        voidReason = (voidReason ?? "").Trim();
        if (voidReason.Length < 3) throw new BusinessException("Correction reason is required.");
        amount = decimal.Round(amount, 2);
        if (amount <= 0) throw new BusinessException("Corrected donation amount must be greater than zero.");

        string origRef;
        using (var db = Db.Open())
        {
            var orig = db.Donations.AsNoTracking().FirstOrDefault(x => x.DonationID == originalDonationId)
                ?? throw new BusinessException("Original donation not found.");
            Guard.SameOrg(orig.OrgID);
            origRef = orig.ReferenceNo;
        }

        Void(originalDonationId, $"Corrected & re-recorded: {voidReason}");
        string corrRemarks = string.IsNullOrWhiteSpace(remarks)
            ? $"Correction for {origRef}: {voidReason}"
            : $"{remarks.Trim()} [Correction for {origRef}]";
        return Record(donorId, amount, donationDate, classification, designatedProgramId, corrRemarks);
    }
}

// =====================================================================================
//  FUND ALLOCATION MANAGEMENT (UC-22, UC-23)
// =====================================================================================
public static class AllocationService
{
    public record AllocationRow(int AllocationID, int DonationID, string ReferenceNo, string DonorName,
        int ProgramID, string ProgramCode, string ProgramName, decimal AllocatedAmount, DateTime AllocationDate,
        string AllocationType, string Status, string ReverseReason, string AllocatedByName, string SyncStatus = "Synced", DateTime? UpdatedAt = null)
    {
        public string DateText => Fmt.Date(AllocationDate);
        public string AmountText => Fmt.Peso(AllocatedAmount);
        public bool CanReverse => Status == "Active" && AllocationType == "Manual";
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public record GeneralDonationOption(int DonationID, string ReferenceNo, string DonorName, DateTime DonationDate, decimal TotalAmount, decimal Unallocated)
    {
        public string Display => $"{ReferenceNo} — {DonorName} (Unallocated: {Fmt.Peso(Unallocated)} of {Fmt.Peso(TotalAmount)})";
    }

    public static List<AllocationRow> List(int? programId = null, string? type = null, string? status = null)
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        var q = db.FundAllocations.AsNoTracking()
            .Include(a => a.Donation).ThenInclude(d => d!.Donor)
            .Include(a => a.Program)
            .Include(a => a.AllocatedByUser)
            .AsQueryable();

        if (programId is int pid && pid > 0) q = q.Where(a => a.ProgramID == pid);
        if (!string.IsNullOrEmpty(type) && type != "All") q = q.Where(a => a.AllocationType == type);
        if (!string.IsNullOrEmpty(status) && status != "All") q = q.Where(a => a.Status == status);

        return q.OrderByDescending(a => a.AllocationDate).ThenByDescending(a => a.AllocationID).ToList()
            .Select(a => new AllocationRow(
                a.AllocationID, a.DonationID, a.Donation?.ReferenceNo ?? "-", a.Donation?.Donor?.DonorName ?? "-",
                a.ProgramID, a.Program?.ProgramCode ?? "-", a.Program?.ProgramName ?? "-",
                a.AllocatedAmount, a.AllocationDate, a.AllocationType, a.Status, a.ReverseReason ?? "", a.AllocatedByUser?.FullName ?? "-", a.SyncStatus, a.UpdatedAt
            )).ToList();
    }

    public static List<AllocationRow> HistoryByDonation(int donationId)
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        return db.FundAllocations.AsNoTracking()
            .Include(a => a.Donation).ThenInclude(d => d!.Donor)
            .Include(a => a.Program)
            .Include(a => a.AllocatedByUser)
            .Where(a => a.DonationID == donationId)
            .OrderByDescending(a => a.AllocationDate).ThenByDescending(a => a.AllocationID)
            .ToList()
            .Select(a => new AllocationRow(
                a.AllocationID, a.DonationID, a.Donation?.ReferenceNo ?? "-", a.Donation?.Donor?.DonorName ?? "-",
                a.ProgramID, a.Program?.ProgramCode ?? "-", a.Program?.ProgramName ?? "-",
                a.AllocatedAmount, a.AllocationDate, a.AllocationType, a.Status, a.ReverseReason ?? "", a.AllocatedByUser?.FullName ?? "-", a.SyncStatus, a.UpdatedAt
            )).ToList();
    }

    public static List<AllocationRow> HistoryByProgram(int programId)
    {
        Guard.Require(Permission.ViewProgramBalances);
        using var db = Db.Open();
        return db.FundAllocations.AsNoTracking()
            .Include(a => a.Donation).ThenInclude(d => d!.Donor)
            .Include(a => a.Program)
            .Include(a => a.AllocatedByUser)
            .Where(a => a.ProgramID == programId)
            .OrderByDescending(a => a.AllocationDate).ThenByDescending(a => a.AllocationID)
            .ToList()
            .Select(a => new AllocationRow(
                a.AllocationID, a.DonationID, a.Donation?.ReferenceNo ?? "-", a.Donation?.Donor?.DonorName ?? "-",
                a.ProgramID, a.Program?.ProgramCode ?? "-", a.Program?.ProgramName ?? "-",
                a.AllocatedAmount, a.AllocationDate, a.AllocationType, a.Status, a.ReverseReason ?? "", a.AllocatedByUser?.FullName ?? "-", a.SyncStatus, a.UpdatedAt
            )).ToList();
    }

    public static List<GeneralDonationOption> GeneralDonationsWithUnallocated()
    {
        Guard.Require(Permission.AllocateFunds);
        using var db = Db.Open();
        var unalloc = Funds.UnallocatedAll(db);
        return db.Donations.AsNoTracking().Include(d => d.Donor)
            .Where(d => d.Classification == "General" && d.Status == "Recorded")
            .OrderBy(d => d.DonationDate).ToList()
            .Select(d => new GeneralDonationOption(d.DonationID, d.ReferenceNo, d.Donor?.DonorName ?? "-",
                d.DonationDate, d.Amount, unalloc.GetValueOrDefault(d.DonationID, 0)))
            .Where(x => x.Unallocated > 0)
            .ToList();
    }

    public static decimal TotalUnallocatedGeneral()
    {
        Guard.Require(Permission.ViewDonors);
        using var db = Db.Open();
        var unalloc = Funds.UnallocatedAll(db);
        return db.Donations.AsNoTracking()
            .Where(d => d.Classification == "General" && d.Status == "Recorded")
            .Select(d => d.DonationID).ToList()
            .Sum(id => unalloc.GetValueOrDefault(id, 0));
    }

    /// <summary>Allocate General Donation to Selected Program (transactional).</summary>
    public static FundAllocation AllocateGeneral(int donationId, int programId, decimal amount)
    {
        Guard.Require(Permission.AllocateFunds);
        var org = Guard.Org();
        amount = decimal.Round(amount, 2);
        if (amount <= 0) throw new BusinessException("Allocated amount must be greater than zero.");
        if (amount > 9_999_999_999.99m) throw new BusinessException("Amount exceeds the maximum allowed limit.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var donation = db.Donations.Find(donationId) ?? throw new BusinessException("Donation not found.");
        Guard.SameOrg(donation.OrgID);
        if (donation.Status != "Recorded") throw new BusinessException("Cannot allocate from a Voided donation.");
        if (donation.Classification != "General") throw new BusinessException("Only General donations can be manually allocated.");

        var unalloc = Funds.Unallocated(db, donation);
        if (amount > unalloc)
            throw new BusinessException(
                $"Allocation Exceeds Unallocated Funds\n" +
                $"• Donation: {donation.ReferenceNo}\n" +
                $"• Requested amount: {Fmt.Peso(amount)}\n" +
                $"• Unallocated available: {Fmt.Peso(unalloc)}\n" +
                $"• Difference: {Fmt.Peso(amount - unalloc)}\n" +
                "Suggested Action: Reduce the allocation amount to match the unallocated General pool.");

        var prog = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(prog.OrgID);
        if (prog.Status != "Active") throw new BusinessException("Cannot allocate funds to a Closed program.");

        var alloc = new FundAllocation
        {
            OrgID = org,
            DonationID = donationId,
            ProgramID = programId,
            AllocatedBy = Session.UserID,
            AllocatedAmount = decimal.Round(amount, 2),
            AllocationDate = DateTime.Today,
            AllocationType = "Manual",
            Status = "Active"
        };
        db.FundAllocations.Add(alloc);
        db.SaveChanges();
        Audit.Write(db, "Create", "FundAllocations", alloc.AllocationID,
            $"Allocated {Fmt.Peso(alloc.AllocatedAmount)} from {donation.ReferenceNo} to '{prog.ProgramName}'");
        db.SaveChanges();
        tx.Commit();
        return alloc;
    }

    public static (string ProgramName, decimal BeforeAvail, decimal AfterAvail) ReverseImpactPreview(int allocationId)
    {
        Guard.Require(Permission.ReverseAllocations);
        using var db = Db.Open();
        var a = db.FundAllocations.AsNoTracking().Include(x => x.Program).FirstOrDefault(x => x.AllocationID == allocationId)
                ?? throw new BusinessException("Allocation not found.");
        Guard.SameOrg(a.OrgID);
        var bal = Funds.Balance(db, a.ProgramID);
        return (a.Program?.ProgramName ?? "-", bal.Available, bal.Available - a.AllocatedAmount);
    }

    /// <summary>Reverse General/Manual allocation (transactional + Available Balance protection).</summary>
    public static void Reverse(int allocationId, string reason, DateTime? expectedUpdatedAt = null)
    {
        Guard.Require(Permission.ReverseAllocations);
        reason = (reason ?? "").Trim();
        if (reason.Length < 3) throw new BusinessException("A reason is required to reverse an allocation.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var a = db.FundAllocations.Include(x => x.Donation).Include(x => x.Program)
                    .FirstOrDefault(x => x.AllocationID == allocationId)
                ?? throw new BusinessException("Allocation not found.");
        Guard.SameOrg(a.OrgID);
        if (expectedUpdatedAt is DateTime exp && Math.Abs((a.UpdatedAt - exp).TotalSeconds) > 1.0)
            throw new BusinessException("Record Changed: This allocation was recently updated by another action. Please refresh and try again.");
        if (a.Status == "Reversed") throw new BusinessException("This allocation is already reversed.");
        if (a.AllocationType == "Auto")
            throw new BusinessException("Restricted allocations are auto-created and can only be reversed by voiding the Restricted donation.");

        var bal = Funds.Balance(db, a.ProgramID);
        if (bal.Available - a.AllocatedAmount < 0)
            throw new BusinessException(
                $"Cannot Reverse Allocation — Funds Already Committed or Disbursed\n" +
                $"• Program: {bal.Program.ProgramName}\n" +
                $"• Reversal amount: {Fmt.Peso(a.AllocatedAmount)}\n" +
                $"• Available Balance: {Fmt.Peso(bal.Available)}\n" +
                $"• Shortfall: {Fmt.Peso(a.AllocatedAmount - bal.Available)}\n" +
                "Suggested Action: Allocate replacement funds or cancel un-disbursed commitments before reversing.");

        a.Status = "Reversed";
        a.ReverseReason = reason;
        Audit.WriteChange(db, "Reverse", "FundAllocations", a.AllocationID,
            $"Reversed {Fmt.Peso(a.AllocatedAmount)} from '{a.Program?.ProgramName}' ({a.Donation?.ReferenceNo})",
            "Active", "Reversed", reason);
        db.SaveChanges();
        tx.Commit();
    }
}

// =====================================================================================
//  EXPENSE REQUESTS, APPROVALS & DISBURSEMENTS (UC-24, UC-30..36)
// =====================================================================================
public static class ExpenseService
{
    public record RequestRow(int RequestID, string RequestNo, int ProgramID, string ProgramCode, string ProgramName,
        int CategoryID, string CategoryName, int RequestedBy, string RequestedByName, decimal Amount, string Purpose,
        DateTime DateRequested, int RequiredApprovals, string Status,
        string Step1Approver, DateTime? Step1Date, string Step1Remarks,
        string Step2Approver, DateTime? Step2Date, string Step2Remarks,
        string VoucherNo, DateTime? DisbursementDate, decimal AvailableBalance, bool CanCurrentApproverAct,
        bool Step1Inactive = false, string SyncStatus = "Synced",
        string AttachmentName = "", string AttachmentPath = "", string RevisionNotes = "", DateTime? UpdatedAt = null,
        decimal DisbursedAmount = 0m)
    {
        public string DateText => Fmt.Date(DateRequested);
        public string AmountText => Fmt.Peso(Amount);
        public string DisbursedAmountText => Fmt.Peso(DisbursedAmount);
        public decimal RemainingToDisburse => Math.Max(0m, Amount - DisbursedAmount);
        public string RemainingToDisburseText => Fmt.Peso(RemainingToDisburse);
        public string AvailableText => Fmt.Peso(AvailableBalance);
        public int AgeDays => Math.Max(0, (DateTime.Today - DateRequested.Date).Days);
        public bool IsOverdue => (Status == "Pending" || Status == "Partially Approved") && AgeDays > 3;
        public string SlaText => IsOverdue ? $"Overdue ({AgeDays}d)" : Status is "Pending" or "Partially Approved" ? $"{AgeDays}d open" : "-";
        public string Step1Display => string.IsNullOrEmpty(Step1Approver) ? "" : Step1Inactive ? $"{Step1Approver} (Inactive)" : Step1Approver;
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
        public bool IsDraft => Status == "Draft";
        public bool IsReturned => Status == "Returned";
        public bool HasAttachment => !string.IsNullOrWhiteSpace(AttachmentName);
        public string ApprovalProgress
        {
            get
            {
                if (Status == "Draft") return "Draft";
                if (Status == "Returned") return "Returned";
                if (Status == "Rejected") return "Rejected";
                if (Status == "Cancelled") return "Cancelled";
                int done = (string.IsNullOrEmpty(Step1Approver) ? 0 : 1) + (string.IsNullOrEmpty(Step2Approver) ? 0 : 1);
                return $"{done} of {RequiredApprovals}";
            }
        }
        public int NextStepNo => string.IsNullOrEmpty(Step1Approver) ? 1 : 2;
        public bool CanEditOrCancel => Status is "Draft" or "Pending" or "Returned" && RequestedBy == Session.UserID;
        public bool CanSubmitDraft => Status is "Draft" or "Returned" && RequestedBy == Session.UserID;
        public bool CanDisburse => Status is "Approved" or "Partially Disbursed" && RemainingToDisburse > 0 && Session.RoleID == Roles.FinanceOfficer;
    }

    public record DisbursementRow(int DisbursementID, int RequestID, string RequestNo, string ProgramName, string CategoryName,
        string RequestedByName, decimal Amount, DateTime DisbursementDate, string VoucherNo, string ReleasedByName, string Remarks, Guid GlobalID, string SyncStatus = "Synced",
        string PaymentMethod = "Cash", string PaymentReference = "", string PayeeName = "", bool IsPartial = false)
    {
        public string DateText => Fmt.Date(DisbursementDate);
        public string AmountText => Fmt.Peso(Amount);
        public string SealCode => Fmt.Seal(GlobalID);
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
        public string MethodSummary => string.IsNullOrWhiteSpace(PaymentReference) ? PaymentMethod : $"{PaymentMethod} ({PaymentReference})";
    }

    public static string NextRequestNo()
    {
        Guard.Require(Permission.SubmitExpenseRequests);
        using var db = Db.Open();
        return RefNo.Next(db.ExpenseRequests.AsNoTracking().Select(r => r.RequestNo).ToList(), "ER");
    }

    public static string NextVoucherNo()
    {
        Guard.Require(Permission.DisburseFunds);
        using var db = Db.Open();
        return RefNo.Next(db.Disbursements.AsNoTracking().Select(d => d.VoucherNo).ToList(), "CV");
    }

    public static List<RequestRow> List(string? status = null, int? programId = null, bool onlyMine = false,
        bool onlyActionableByApprover = false, string? search = null)
    {
        Guard.VerifyLiveSession();
        Guard.Role(Roles.FinanceOfficer, Roles.ApprovingOfficer, Roles.ProgramCoordinator, Roles.Administrator);
        using var db = Db.Open();

        var balances = Funds.Balances(db).ToDictionary(b => b.Program.ProgramID, b => b.Available);
        var approvals = db.ExpenseApprovals.AsNoTracking().Include(a => a.Approver).ToList()
            .GroupBy(a => a.RequestID).ToDictionary(g => g.Key, g => g.OrderBy(x => x.StepNo).ToList());
        var disbs = db.Disbursements.AsNoTracking().ToList()
            .GroupBy(d => d.RequestID).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DisbursementID).ToList());

        var q = db.ExpenseRequests.AsNoTracking()
            .Include(r => r.Program)
            .Include(r => r.Category)
            .Include(r => r.RequestedByUser)
            .AsQueryable();

        if (onlyMine || Session.RoleID == Roles.ProgramCoordinator)
            q = q.Where(r => r.RequestedBy == Session.UserID);
        if (!string.IsNullOrEmpty(status) && status != "All")
            q = q.Where(r => r.Status == status);
        if (programId is int pid && pid > 0)
            q = q.Where(r => r.ProgramID == pid);

        var list = q.OrderByDescending(r => r.DateRequested).ThenByDescending(r => r.RequestID).ToList()
            .Select(r =>
            {
                approvals.TryGetValue(r.RequestID, out var appList);
                var s1 = appList?.FirstOrDefault(a => a.StepNo == 1);
                var s2 = appList?.FirstOrDefault(a => a.StepNo == 2);
                disbs.TryGetValue(r.RequestID, out var disbList);
                var latestDisb = disbList?.FirstOrDefault();
                decimal totalReleased = disbList?.Sum(x => x.Amount) ?? 0m;
                string vouchers = disbList != null && disbList.Count > 0 ? string.Join(", ", disbList.Select(x => x.VoucherNo)) : "";

                bool canAct = Session.RoleID == Roles.ApprovingOfficer
                    && r.RequestedBy != Session.UserID
                    && (r.Status == "Pending" || r.Status == "Partially Approved")
                    && !(appList?.Any(a => a.ApproverID == Session.UserID) ?? false);

                return new RequestRow(
                    r.RequestID, r.RequestNo, r.ProgramID, r.Program?.ProgramCode ?? "-", r.Program?.ProgramName ?? "-",
                    r.CategoryID, r.Category?.CategoryName ?? "-", r.RequestedBy, r.RequestedByUser?.FullName ?? "-",
                    r.Amount, r.Purpose, r.DateRequested, r.RequiredApprovals, r.Status,
                    s1?.Approver?.FullName ?? "", s1?.DecisionDate, s1?.Remarks ?? "",
                    s2?.Approver?.FullName ?? "", s2?.DecisionDate, s2?.Remarks ?? "",
                    vouchers, latestDisb?.DisbursementDate,
                    balances.GetValueOrDefault(r.ProgramID, 0), canAct,
                    s1?.Approver != null && s1.Approver.Status != "Active", r.SyncStatus,
                    r.AttachmentName ?? "", r.AttachmentPath ?? "", r.RevisionNotes ?? "", r.UpdatedAt, totalReleased);
            }).ToList();

        if (onlyActionableByApprover)
            list = list.Where(r => r.CanCurrentApproverAct).ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            list = list.Where(r => r.RequestNo.ToLower().Contains(s) || r.ProgramName.ToLower().Contains(s) ||
                                   r.CategoryName.ToLower().Contains(s) || r.Purpose.ToLower().Contains(s) ||
                                   r.RequestedByName.ToLower().Contains(s)).ToList();
        }
        return list;
    }

    static string FormatInsufficientFunds(string actionLabel, string programName, decimal requested, decimal available)
        => $"Insufficient Available Funds ({actionLabel})\n" +
           $"Your action cannot proceed because '{programName}' does not have enough available funds.\n" +
           $"• Requested amount: {Fmt.Peso(requested)}\n" +
           $"• Available funds: {Fmt.Peso(available)}\n" +
           $"• Difference: {Fmt.Peso(Math.Max(0m, requested - available))}\n" +
           "Suggested Action: Reduce the requested amount or check whether additional eligible funds can be allocated.";

    /// <summary>Save expense request as Draft without submitting into approval queue.</summary>
    public static ExpenseRequest SaveDraft(int? draftRequestId, int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null)
    {
        Guard.Require(Permission.SubmitExpenseRequests);
        var orgId = Guard.Org();
        amount = decimal.Round(amount, 2);
        purpose = (purpose ?? "").Trim();
        if (amount <= 0) throw new BusinessException("Draft amount must be greater than zero.");
        if (amount > 9_999_999_999.99m) throw new BusinessException("Amount exceeds the maximum allowed limit.");
        if (purpose.Length < 4) throw new BusinessException("Please describe the purpose of this expense draft (at least 4 characters).");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        if (!db.ProgramCoordinators.Any(pc => pc.ProgramID == programId && pc.UserID == Session.UserID && pc.Status == "Active"))
            throw new UnauthorizedAccessException("You are not assigned to this program.");
        var prog = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(prog.OrgID);
        if (prog.Status != "Active") throw new BusinessException("Cannot save a draft for a Closed program.");
        var cat = db.ExpenseCategories.Find(categoryId) ?? throw new BusinessException("Expense category not found.");
        Guard.SameOrg(cat.OrgID);
        if (cat.Status != "Active") throw new BusinessException("Selected expense category is Inactive.");

        var org = db.Organizations.AsNoTracking().First(o => o.OrgID == orgId);
        int required = (org.ApprovalThreshold > 0 && amount > org.ApprovalThreshold) ? 2 : 1;

        if (draftRequestId is int did)
        {
            var req = db.ExpenseRequests.Find(did) ?? throw new BusinessException("Draft request not found.");
            Guard.SameOrg(req.OrgID);
            if (req.RequestedBy != Session.UserID) throw new UnauthorizedAccessException("You can only edit your own drafts.");
            if (req.Status is not ("Draft" or "Returned")) throw new BusinessException("Only Draft or Returned requests can be saved as draft.");
            req.ProgramID = programId;
            req.CategoryID = categoryId;
            req.Amount = amount;
            req.Purpose = purpose;
            req.RequiredApprovals = required;
            req.Status = "Draft";
            if (!string.IsNullOrWhiteSpace(attachmentName)) { req.AttachmentName = attachmentName; req.AttachmentPath = attachmentPath; }
            Audit.Write(db, "Update", "ExpenseRequests", req.RequestID, $"Saved Draft {req.RequestNo} ({Fmt.Peso(req.Amount)})");
            db.SaveChanges();
            tx.Commit();
            RequestDraftStore.Clear(Session.UserID);
            return req;
        }

        var reqNo = RefNo.Next(db.ExpenseRequests.Select(r => r.RequestNo).ToList(), "ER");
        var draft = new ExpenseRequest
        {
            OrgID = orgId,
            RequestNo = reqNo,
            ProgramID = programId,
            CategoryID = categoryId,
            RequestedBy = Session.UserID,
            Amount = amount,
            Purpose = purpose,
            DateRequested = DateTime.Today,
            RequiredApprovals = required,
            Status = "Draft",
            AttachmentName = attachmentName,
            AttachmentPath = attachmentPath
        };
        db.ExpenseRequests.Add(draft);
        db.SaveChanges();
        Audit.Write(db, "Create", "ExpenseRequests", draft.RequestID, $"Saved Draft {reqNo} for '{prog.ProgramName}' ({Fmt.Peso(draft.Amount)})");
        db.SaveChanges();
        tx.Commit();
        RequestDraftStore.Clear(Session.UserID);
        return draft;
    }

    /// <summary>Submit Expense Request (transactional + live Available Balance & RBAC check).</summary>
    public static ExpenseRequest Submit(int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null, int? existingDraftId = null)
    {
        Guard.Require(Permission.SubmitExpenseRequests);
        var orgId = Guard.Org();
        amount = decimal.Round(amount, 2);
        purpose = (purpose ?? "").Trim();
        if (amount <= 0) throw new BusinessException("Requested amount must be greater than zero.");
        if (amount > 9_999_999_999.99m) throw new BusinessException("Amount exceeds the maximum allowed limit.");
        if (purpose.Length < 4) throw new BusinessException("Please describe the purpose of this expense.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var assigned = db.ProgramCoordinators.Any(pc => pc.ProgramID == programId && pc.UserID == Session.UserID && pc.Status == "Active");
        if (!assigned) throw new UnauthorizedAccessException("You are not assigned to this program.");

        var prog = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(prog.OrgID);
        if (prog.Status != "Active") throw new BusinessException("Cannot submit requests for a Closed program.");

        var cat = db.ExpenseCategories.Find(categoryId) ?? throw new BusinessException("Expense category not found.");
        Guard.SameOrg(cat.OrgID);
        if (cat.Status != "Active") throw new BusinessException("Selected expense category is Inactive.");

        var bal = Funds.Balance(db, programId);
        if (amount > bal.Available)
            throw new BusinessException(FormatInsufficientFunds("Submission Blocked", prog.ProgramName, amount, bal.Available));

        var org = db.Organizations.AsNoTracking().First(o => o.OrgID == orgId);
        if (org.RequireExpenseAttachment && string.IsNullOrWhiteSpace(attachmentName))
        {
            bool hasExistingAtt = existingDraftId is int dchk && !string.IsNullOrWhiteSpace(db.ExpenseRequests.AsNoTracking().Where(x => x.RequestID == dchk).Select(x => x.AttachmentName).FirstOrDefault());
            if (!hasExistingAtt)
                throw new BusinessException("Organization policy requires attaching a supporting document (quotation/bill/memo) before submitting an expense request.");
        }
        int required = (org.ApprovalThreshold > 0 && amount > org.ApprovalThreshold) ? 2 : 1;

        if (existingDraftId is int did)
        {
            var reqExisting = db.ExpenseRequests.Find(did) ?? throw new BusinessException("Draft request not found.");
            Guard.SameOrg(reqExisting.OrgID);
            if (reqExisting.RequestedBy != Session.UserID) throw new UnauthorizedAccessException("You can only submit your own drafts.");
            if (reqExisting.Status is not ("Draft" or "Returned")) throw new BusinessException("Only Draft or Returned requests can be submitted.");
            var prev = reqExisting.Status;
            reqExisting.ProgramID = programId;
            reqExisting.CategoryID = categoryId;
            reqExisting.Amount = amount;
            reqExisting.Purpose = purpose;
            reqExisting.DateRequested = DateTime.Today;
            reqExisting.RequiredApprovals = required;
            reqExisting.Status = "Pending";
            reqExisting.RevisionNotes = null;
            if (!string.IsNullOrWhiteSpace(attachmentName)) { reqExisting.AttachmentName = attachmentName; reqExisting.AttachmentPath = attachmentPath; }
            var oldApps = db.ExpenseApprovals.Where(a => a.RequestID == did).ToList();
            if (oldApps.Count > 0) db.ExpenseApprovals.RemoveRange(oldApps);
            Audit.WriteChange(db, "Submit", "ExpenseRequests", reqExisting.RequestID,
                $"Submitted {reqExisting.RequestNo} for '{prog.ProgramName}' ({Fmt.Peso(reqExisting.Amount)}, {required} approval(s) required)",
                prev, "Pending");
            db.SaveChanges();
            tx.Commit();
            RequestDraftStore.Clear(Session.UserID);
            return reqExisting;
        }

        var reqNo = RefNo.Next(db.ExpenseRequests.Select(r => r.RequestNo).ToList(), "ER");
        var req = new ExpenseRequest
        {
            OrgID = orgId,
            RequestNo = reqNo,
            ProgramID = programId,
            CategoryID = categoryId,
            RequestedBy = Session.UserID,
            Amount = decimal.Round(amount, 2),
            Purpose = purpose,
            DateRequested = DateTime.Today,
            RequiredApprovals = required,
            Status = "Pending",
            AttachmentName = attachmentName,
            AttachmentPath = attachmentPath
        };
        db.ExpenseRequests.Add(req);
        db.SaveChanges();
        Audit.Write(db, "Create", "ExpenseRequests", req.RequestID,
            $"Submitted {reqNo} for '{prog.ProgramName}' ({Fmt.Peso(req.Amount)}, {required} approval{(required > 1 ? "s" : "")} required{(string.IsNullOrWhiteSpace(attachmentName) ? "" : $", attachment: {attachmentName}")})");
        db.SaveChanges();
        tx.Commit();
        RequestDraftStore.Clear(Session.UserID);
        return req;
    }

    /// <summary>Edit Draft, Pending, or Returned Expense Request (with concurrency & resubmission support).</summary>
    public static void UpdatePending(int requestId, int programId, int categoryId, decimal amount, string purpose,
        string? attachmentName = null, string? attachmentPath = null, bool submitNow = false, DateTime? expectedUpdatedAt = null)
    {
        Guard.Require(Permission.SubmitExpenseRequests);
        amount = decimal.Round(amount, 2);
        purpose = (purpose ?? "").Trim();
        if (amount <= 0) throw new BusinessException("Requested amount must be greater than zero.");
        if (amount > 9_999_999_999.99m) throw new BusinessException("Amount exceeds the maximum allowed limit.");
        if (purpose.Length < 4) throw new BusinessException("Please describe the purpose of this expense.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var req = db.ExpenseRequests.Find(requestId) ?? throw new BusinessException("Expense request not found.");
        Guard.SameOrg(req.OrgID);
        if (expectedUpdatedAt is DateTime exp && Math.Abs((req.UpdatedAt - exp).TotalSeconds) > 1.0)
            throw new BusinessException("Record Changed: This request was modified elsewhere while open. Please refresh and review before saving.");
        if (req.RequestedBy != Session.UserID) throw new UnauthorizedAccessException("You can only edit your own requests.");
        if (req.Status is not ("Draft" or "Pending" or "Returned"))
            throw new BusinessException("Only Draft, Pending, or Returned requests (before final approval) can be edited.");

        if (!db.ProgramCoordinators.Any(pc => pc.ProgramID == programId && pc.UserID == Session.UserID && pc.Status == "Active"))
            throw new UnauthorizedAccessException("You are not assigned to this program.");

        var prog = db.Programs.Find(programId) ?? throw new BusinessException("Program not found.");
        Guard.SameOrg(prog.OrgID);
        if (prog.Status != "Active") throw new BusinessException("Cannot assign a Closed program.");
        var cat = db.ExpenseCategories.Find(categoryId) ?? throw new BusinessException("Category not found.");
        Guard.SameOrg(cat.OrgID);
        if (cat.Status != "Active") throw new BusinessException("Selected category is Inactive.");

        var bal = Funds.Balance(db, programId);
        if (amount > bal.Available)
            throw new BusinessException(FormatInsufficientFunds("Edit Blocked", prog.ProgramName, amount, bal.Available));

        var org = db.Organizations.AsNoTracking().First(o => o.OrgID == req.OrgID);
        var oldAmt = req.Amount;
        var prevStatus = req.Status;
        string? effectiveName = !string.IsNullOrWhiteSpace(attachmentName) ? attachmentName.Trim() : req.AttachmentName;
        string? effectivePath = !string.IsNullOrWhiteSpace(attachmentName) ? attachmentPath : req.AttachmentPath;
        if ((prevStatus == "Returned" || submitNow) && org.RequireExpenseAttachment && string.IsNullOrWhiteSpace(effectiveName))
            throw new BusinessException("Organization policy requires a supporting document attachment before submitting this expense request.");

        req.ProgramID = programId;
        req.CategoryID = categoryId;
        req.Amount = decimal.Round(amount, 2);
        req.Purpose = purpose;
        req.RequiredApprovals = (org.ApprovalThreshold > 0 && req.Amount > org.ApprovalThreshold) ? 2 : 1;
        if (!string.IsNullOrWhiteSpace(attachmentName)) { req.AttachmentName = effectiveName; req.AttachmentPath = effectivePath; }

        if (prevStatus == "Returned" || submitNow)
        {
            req.Status = "Pending";
            req.RevisionNotes = null;
            var oldApps = db.ExpenseApprovals.Where(a => a.RequestID == requestId).ToList();
            if (oldApps.Count > 0) db.ExpenseApprovals.RemoveRange(oldApps);
        }

        Audit.WriteChange(db, "Update", "ExpenseRequests", req.RequestID,
            $"Updated {req.RequestNo}", $"{prevStatus} ({Fmt.Peso(oldAmt)})", $"{req.Status} ({Fmt.Peso(req.Amount)})");
        db.SaveChanges();
        tx.Commit();
    }

    /// <summary>Cancel Draft, Pending, or Returned Expense Request.</summary>
    public static void CancelPending(int requestId, string reason)
    {
        Guard.Require(Permission.SubmitExpenseRequests);
        reason = (reason ?? "").Trim();
        if (reason.Length < 3) throw new BusinessException("Please provide a reason for cancelling the request.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var req = db.ExpenseRequests.Find(requestId) ?? throw new BusinessException("Expense request not found.");
        Guard.SameOrg(req.OrgID);
        if (req.RequestedBy != Session.UserID) throw new UnauthorizedAccessException("You can only cancel your own requests.");
        if (req.Status is not ("Draft" or "Pending" or "Returned"))
            throw new BusinessException("Only Draft, Pending, or Returned requests can be cancelled.");

        var prev = req.Status;
        req.Status = "Cancelled";
        Audit.WriteChange(db, "Update", "ExpenseRequests", req.RequestID, $"Cancelled {req.RequestNo}", prev, "Cancelled", reason);
        db.SaveChanges();
        tx.Commit();
    }

    /// <summary>Approve, Return for Revision, or Reject Expense Request (Step 1 or 2, atomic + separation of duties + concurrency check).</summary>
    public static void Decide(int requestId, bool approve, string? remarks, bool returnForRevision = false, DateTime? expectedUpdatedAt = null)
    {
        Guard.Require(Permission.ApproveExpenseRequests);
        var orgId = Guard.Org();
        remarks = remarks?.Trim();
        if ((!approve || returnForRevision) && string.IsNullOrWhiteSpace(remarks))
            throw new BusinessException(returnForRevision
                ? "Revision remarks are required when returning a request for revision."
                : "Remarks are required when rejecting an expense request.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var req = db.ExpenseRequests.Include(r => r.Program).FirstOrDefault(r => r.RequestID == requestId)
                  ?? throw new BusinessException("Expense request not found.");
        Guard.SameOrg(req.OrgID);

        if (expectedUpdatedAt is DateTime exp && Math.Abs((req.UpdatedAt - exp).TotalSeconds) > 1.0)
            throw new BusinessException("Record Changed: Another user updated this request since you opened it. Please refresh the queue and review the latest status.");

        if (req.RequestedBy == Session.UserID)
            throw new BusinessException("Separation of duties violation: you cannot decide your own expense request.");

        if (req.Status is not ("Pending" or "Partially Approved"))
            throw new BusinessException($"This request is already '{req.Status}' and cannot be decided.");

        var existing = db.ExpenseApprovals.Where(a => a.RequestID == requestId).OrderBy(a => a.StepNo).ToList();
        if (!returnForRevision && existing.Any(a => a.ApproverID == Session.UserID))
            throw new BusinessException("You have already recorded a decision on this request. A second approval must come from a different Approving Officer.");

        if (returnForRevision)
        {
            var prev = req.Status;
            req.Status = "Returned";
            req.RevisionNotes = remarks;
            if (existing.Count > 0) db.ExpenseApprovals.RemoveRange(existing);
            Audit.WriteChange(db, "Return", "ExpenseRequests", req.RequestID,
                $"Returned {req.RequestNo} for revision", prev, "Returned", remarks);
            db.SaveChanges();
            tx.Commit();
            return;
        }

        int stepNo = existing.Count + 1;
        if (stepNo > req.RequiredApprovals)
            throw new BusinessException("All required approval steps have already been completed.");

        if (!approve)
        {
            var prev = req.Status;
            db.ExpenseApprovals.Add(new ExpenseApproval
            {
                OrgID = orgId,
                RequestID = requestId,
                ApproverID = Session.UserID,
                StepNo = stepNo,
                Decision = "Rejected",
                DecisionDate = DateTime.Now,
                Remarks = remarks
            });
            req.Status = "Rejected";
            Audit.WriteChange(db, "Reject", "ExpenseRequests", req.RequestID,
                $"Rejected {req.RequestNo} at Step {stepNo}/{req.RequiredApprovals}", prev, "Rejected", remarks);
            db.SaveChanges();
            tx.Commit();
            return;
        }

        // Final approval: re-check Available Balance inside transaction
        bool isFinal = stepNo == req.RequiredApprovals;
        if (isFinal)
        {
            var bal = Funds.Balance(db, req.ProgramID);
            if (req.Amount > bal.Available)
                throw new BusinessException(FormatInsufficientFunds("Final Approval Blocked", req.Program?.ProgramName ?? "Selected program", req.Amount, bal.Available));
        }

        db.ExpenseApprovals.Add(new ExpenseApproval
        {
            OrgID = orgId,
            RequestID = requestId,
            ApproverID = Session.UserID,
            StepNo = stepNo,
            Decision = "Approved",
            DecisionDate = DateTime.Now,
            Remarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks
        });

        var prevStatus = req.Status;
        req.Status = isFinal ? "Approved" : "Partially Approved";
        Audit.WriteChange(db, "Approve", "ExpenseRequests", req.RequestID,
            $"Approved {req.RequestNo} (Step {stepNo} of {req.RequiredApprovals})", prevStatus, req.Status, remarks);
        db.SaveChanges();
        tx.Commit();
    }

    /// <summary>Record Partial or Full Disbursement of Approved Expense (Finance Officer).</summary>
    public static Disbursement Disburse(int requestId, string voucherNo, string? remarks, DateTime? expectedUpdatedAt = null,
        decimal? amountToRelease = null, string paymentMethod = "Cash", string? paymentReference = null, string? payeeName = null)
    {
        Guard.Require(Permission.DisburseFunds);
        var orgId = Guard.Org();
        voucherNo = (voucherNo ?? "").Trim();
        paymentMethod = string.IsNullOrWhiteSpace(paymentMethod) ? "Cash" : paymentMethod.Trim();
        if (voucherNo.Length < 2) throw new BusinessException("Voucher / receipt number is required.");
        if (paymentMethod is not ("Cash" or "Bank Transfer" or "Check" or "E-Wallet"))
            throw new BusinessException("Payment method must be Cash, Bank Transfer, Check, or E-Wallet.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var req = db.ExpenseRequests.Include(r => r.Program).Include(r => r.RequestedByUser)
                    .FirstOrDefault(r => r.RequestID == requestId)
                  ?? throw new BusinessException("Expense request not found.");
        Guard.SameOrg(req.OrgID);

        if (expectedUpdatedAt is DateTime exp && Math.Abs((req.UpdatedAt - exp).TotalSeconds) > 1.0)
            throw new BusinessException("Record Changed: This request was modified while open. Please refresh before releasing cash.");

        if (req.Status is not ("Approved" or "Partially Disbursed"))
            throw new BusinessException("Only Approved or Partially Disbursed requests (with all required approvals) can be disbursed.");

        int approvalCount = db.ExpenseApprovals.Count(a => a.RequestID == requestId && a.Decision == "Approved");
        if (approvalCount < req.RequiredApprovals)
            throw new BusinessException($"Required approvals incomplete ({approvalCount}/{req.RequiredApprovals}). Cannot disburse until all approvals are recorded.");

        decimal alreadyDisbursed = db.Disbursements.AsNoTracking()
            .Where(d => d.RequestID == requestId)
            .Select(d => d.Amount).ToList().Sum();
        decimal remainingAllowed = decimal.Round(req.Amount - alreadyDisbursed, 2);
        if (remainingAllowed <= 0)
            throw new BusinessException("This expense request has already been 100% disbursed.");

        decimal releaseAmt = decimal.Round(amountToRelease ?? remainingAllowed, 2);
        if (releaseAmt <= 0) throw new BusinessException("Disbursement amount must be greater than zero.");
        if (releaseAmt > remainingAllowed)
            throw new BusinessException($"Cannot over-disburse: Requested release ({Fmt.Peso(releaseAmt)}) exceeds remaining approved balance ({Fmt.Peso(remainingAllowed)} of {Fmt.Peso(req.Amount)}).");

        var lowerV = voucherNo.ToLower();
        if (db.Disbursements.Any(d => d.VoucherNo.ToLower() == lowerV))
            throw new BusinessException($"Voucher number '{voucherNo}' has already been used.");

        var bal = Funds.Balance(db, req.ProgramID);
        if (releaseAmt > bal.FundBalance)
            throw new BusinessException(FormatInsufficientFunds("Disbursement Blocked", req.Program?.ProgramName ?? "Selected program", releaseAmt, bal.FundBalance));

        bool isPartial = (alreadyDisbursed + releaseAmt) < req.Amount;
        var prevStatus = req.Status;
        var nextStatus = isPartial ? "Partially Disbursed" : "Disbursed";

        var disb = new Disbursement
        {
            OrgID = orgId,
            RequestID = requestId,
            ReleasedBy = Session.UserID,
            Amount = releaseAmt,
            DisbursementDate = DateTime.Today,
            VoucherNo = voucherNo,
            Remarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim(),
            PaymentMethod = paymentMethod,
            PaymentReference = string.IsNullOrWhiteSpace(paymentReference) ? null : paymentReference.Trim(),
            PayeeName = string.IsNullOrWhiteSpace(payeeName) ? req.RequestedByUser?.FullName : payeeName.Trim(),
            IsPartial = isPartial
        };
        db.Disbursements.Add(disb);
        req.Status = nextStatus;
        db.SaveChanges();

        Audit.WriteChange(db, "Disburse", "Disbursements", disb.DisbursementID,
            $"Disbursed {(isPartial ? "partial " : "")}{Fmt.Peso(disb.Amount)} via {paymentMethod} for {req.RequestNo} (Voucher {voucherNo})",
            prevStatus, nextStatus, remarks);
        db.SaveChanges();
        tx.Commit();
        return disb;
    }

    public static List<DisbursementRow> ListDisbursements()
    {
        Guard.VerifyLiveSession();
        Guard.Role(Roles.FinanceOfficer, Roles.ApprovingOfficer, Roles.Administrator);
        using var db = Db.Open();
        return db.Disbursements.AsNoTracking()
            .Include(d => d.Request).ThenInclude(r => r!.Program)
            .Include(d => d.Request).ThenInclude(r => r!.Category)
            .Include(d => d.Request).ThenInclude(r => r!.RequestedByUser)
            .Include(d => d.ReleasedByUser)
            .OrderByDescending(d => d.DisbursementDate).ThenByDescending(d => d.DisbursementID)
            .ToList()
            .Select(d => new DisbursementRow(
                d.DisbursementID, d.RequestID, d.Request?.RequestNo ?? "-",
                d.Request?.Program?.ProgramName ?? "-", d.Request?.Category?.CategoryName ?? "-",
                d.Request?.RequestedByUser?.FullName ?? "-", d.Amount, d.DisbursementDate,
                d.VoucherNo, d.ReleasedByUser?.FullName ?? "-", d.Remarks ?? "", d.GlobalID, d.SyncStatus,
                d.PaymentMethod, d.PaymentReference ?? "", d.PayeeName ?? "", d.IsPartial))
            .ToList();
    }
}

// =====================================================================================
//  EXPENSE LIQUIDATION WORKFLOW (Post-Disbursement Accountability)
// =====================================================================================
public static class LiquidationService
{
    public record LiquidationRow(int LiquidationID, string LiquidationNo, int RequestID, string RequestNo,
        int ProgramID, string ProgramCode, string ProgramName, string CategoryName,
        decimal DisbursedAmount, decimal ActualSpent, decimal UnusedAmount, string ReturnMethod,
        string ExpenseBreakdown, string SettlementNotes, string ReceiptName, string ReceiptPath,
        string Status, DateTime DateSubmitted, DateTime? ReviewedDate, string ReviewerRemarks,
        string SubmittedByName, string ReviewedByName, bool IsOverdue, string SyncStatus = "Synced", DateTime? UpdatedAt = null)
    {
        public string DisbursedText => Fmt.Peso(DisbursedAmount);
        public string ActualText => Fmt.Peso(ActualSpent);
        public string UnusedText => Fmt.Peso(UnusedAmount);
        public string DateText => Fmt.Date(DateSubmitted);
        public string ReviewedText => ReviewedDate is DateTime rd ? Fmt.Date(rd) : "-";
        public bool HasReceipt => !string.IsNullOrWhiteSpace(ReceiptName);
        public bool CanReview => Status == "Submitted" && Session.RoleID == Roles.FinanceOfficer;
        public bool CanEditOrSubmit => Status is "Draft" or "Returned for Revision" && Session.RoleID == Roles.ProgramCoordinator;
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public static string NextLiquidationNo()
    {
        Guard.Require(Permission.SubmitLiquidations);
        using var db = Db.Open();
        return RefNo.Next(db.ExpenseLiquidations.AsNoTracking().Select(l => l.LiquidationNo).ToList(), "LQ");
    }

    public static List<LiquidationRow> List(string? status = null, int? programId = null, bool onlyMine = false)
    {
        Guard.VerifyLiveSession();
        if (Session.RoleID == Roles.ProgramCoordinator) Guard.Require(Permission.SubmitLiquidations);
        else Guard.Role(Roles.FinanceOfficer, Roles.ApprovingOfficer, Roles.Administrator);

        using var db = Db.Open();
        var q = db.ExpenseLiquidations.AsNoTracking()
            .Include(l => l.Request).ThenInclude(r => r!.Program)
            .Include(l => l.Request).ThenInclude(r => r!.Category)
            .Include(l => l.SubmittedByUser)
            .Include(l => l.ReviewedByUser)
            .AsQueryable();

        if (onlyMine || Session.RoleID == Roles.ProgramCoordinator)
            q = q.Where(l => l.SubmittedBy == Session.UserID);
        if (!string.IsNullOrEmpty(status) && status != "All")
            q = q.Where(l => l.Status == status);
        if (programId is int pid && pid > 0)
            q = q.Where(l => l.Request!.ProgramID == pid);

        return q.OrderByDescending(l => l.DateSubmitted).ThenByDescending(l => l.LiquidationID).ToList()
            .Select(l =>
            {
                bool overdue = l.Status is "Draft" or "Returned for Revision" && (DateTime.Today - l.DateSubmitted.Date).Days > 7;
                return new LiquidationRow(
                    l.LiquidationID, l.LiquidationNo, l.RequestID, l.Request?.RequestNo ?? "-",
                    l.Request?.ProgramID ?? 0, l.Request?.Program?.ProgramCode ?? "-", l.Request?.Program?.ProgramName ?? "-",
                    l.Request?.Category?.CategoryName ?? "-", l.DisbursedAmount, l.ActualSpent, l.UnusedAmount,
                    l.ReturnMethod, l.ExpenseBreakdown ?? "", l.SettlementNotes ?? "",
                    l.ReceiptName ?? "", l.ReceiptPath ?? "", l.Status, l.DateSubmitted, l.ReviewedDate,
                    l.ReviewerRemarks ?? "", l.SubmittedByUser?.FullName ?? "-", l.ReviewedByUser?.FullName ?? "-",
                    overdue, l.SyncStatus, l.UpdatedAt);
            }).ToList();
    }

    public static List<ExpenseService.RequestRow> EligibleDisbursedRequests()
    {
        Guard.Require(Permission.SubmitLiquidations);
        using var db = Db.Open();
        var existing = db.ExpenseLiquidations.AsNoTracking()
            .Where(l => l.Status != "Returned for Revision")
            .Select(l => l.RequestID).ToHashSet();

        return ExpenseService.List(onlyMine: true)
            .Where(r => r.Status is "Disbursed" or "Partially Disbursed" && r.DisbursedAmount > 0 && !existing.Contains(r.RequestID))
            .ToList();
    }

    public static ExpenseLiquidation Submit(int requestId, decimal actualSpent, string expenseBreakdown,
        string returnMethod = "Returned to Fund", string? settlementNotes = null,
        string? receiptName = null, string? receiptPath = null, bool saveAsDraft = false)
    {
        Guard.Require(Permission.SubmitLiquidations);
        var orgId = Guard.Org();
        actualSpent = decimal.Round(actualSpent, 2);
        expenseBreakdown = (expenseBreakdown ?? "").Trim();
        returnMethod = string.IsNullOrWhiteSpace(returnMethod) ? "Returned to Fund" : returnMethod.Trim();
        if (actualSpent < 0) throw new BusinessException("Actual spent amount cannot be negative.");
        if (!saveAsDraft && expenseBreakdown.Length < 4)
            throw new BusinessException("Please summarize actual expenses incurred before submitting liquidation.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var req = db.ExpenseRequests.Include(r => r.Program).FirstOrDefault(r => r.RequestID == requestId)
            ?? throw new BusinessException("Expense request not found.");
        Guard.SameOrg(req.OrgID);
        if (req.RequestedBy != Session.UserID) throw new UnauthorizedAccessException("You can only liquidate your own disbursed expense requests.");
        if (req.Status is not ("Disbursed" or "Partially Disbursed"))
            throw new BusinessException("Only Disbursed expense requests can be liquidated.");

        decimal disbursedTotal = db.Disbursements.AsNoTracking().Where(d => d.RequestID == requestId).Select(d => d.Amount).ToList().Sum();
        if (disbursedTotal <= 0) throw new BusinessException("No cash has been released yet for this request.");
        if (actualSpent > disbursedTotal)
            throw new BusinessException($"Actual spent ({Fmt.Peso(actualSpent)}) exceeds total disbursed cash ({Fmt.Peso(disbursedTotal)}).");

        decimal unused = decimal.Round(disbursedTotal - actualSpent, 2);
        if (unused == 0) returnMethod = "None";

        var existing = db.ExpenseLiquidations.FirstOrDefault(l => l.RequestID == requestId);
        string status = saveAsDraft ? "Draft" : "Submitted";

        if (existing != null)
        {
            if (existing.Status == "Verified")
                throw new BusinessException("This expense request's liquidation has already been Verified.");
            if (existing.Status == "Submitted" && !saveAsDraft)
                throw new BusinessException("This liquidation is already Submitted and awaiting Finance review.");

            var prev = existing.Status;
            existing.DisbursedAmount = disbursedTotal;
            existing.ActualSpent = actualSpent;
            existing.UnusedAmount = unused;
            existing.ReturnMethod = returnMethod;
            existing.ExpenseBreakdown = expenseBreakdown;
            existing.SettlementNotes = string.IsNullOrWhiteSpace(settlementNotes) ? null : settlementNotes.Trim();
            if (!string.IsNullOrWhiteSpace(receiptName)) { existing.ReceiptName = receiptName; existing.ReceiptPath = receiptPath; }
            existing.Status = status;
            existing.DateSubmitted = DateTime.Today;
            if (!saveAsDraft) existing.ReviewerRemarks = null;
            Audit.WriteChange(db, "Update", "ExpenseLiquidations", existing.LiquidationID,
                $"{(saveAsDraft ? "Saved draft" : "Submitted")} liquidation {existing.LiquidationNo} for {req.RequestNo} (Spent {Fmt.Peso(actualSpent)}, Unused {Fmt.Peso(unused)})",
                prev, status);
            db.SaveChanges();
            tx.Commit();
            return existing;
        }

        var liqNo = RefNo.Next(db.ExpenseLiquidations.Select(l => l.LiquidationNo).ToList(), "LQ");
        var liq = new ExpenseLiquidation
        {
            OrgID = orgId,
            RequestID = requestId,
            SubmittedBy = Session.UserID,
            LiquidationNo = liqNo,
            DisbursedAmount = disbursedTotal,
            ActualSpent = actualSpent,
            UnusedAmount = unused,
            ReturnMethod = returnMethod,
            ExpenseBreakdown = expenseBreakdown,
            SettlementNotes = string.IsNullOrWhiteSpace(settlementNotes) ? null : settlementNotes.Trim(),
            ReceiptName = receiptName,
            ReceiptPath = receiptPath,
            Status = status,
            DateSubmitted = DateTime.Today
        };
        db.ExpenseLiquidations.Add(liq);
        db.SaveChanges();
        Audit.Write(db, "Create", "ExpenseLiquidations", liq.LiquidationID,
            $"{(saveAsDraft ? "Saved draft" : "Submitted")} liquidation {liqNo} for {req.RequestNo} (Disbursed {Fmt.Peso(disbursedTotal)}, Spent {Fmt.Peso(actualSpent)}, Unused {Fmt.Peso(unused)})");
        db.SaveChanges();
        tx.Commit();
        return liq;
    }

    public static void Review(int liquidationId, bool verify, string? remarks, DateTime? expectedUpdatedAt = null)
    {
        Guard.Require(Permission.ReviewLiquidations);
        remarks = remarks?.Trim();
        if (!verify && string.IsNullOrWhiteSpace(remarks))
            throw new BusinessException("Revision remarks are required when returning a liquidation for revision.");

        using var db = Db.Open();
        using var tx = db.Database.BeginTransaction();
        var liq = db.ExpenseLiquidations.Include(l => l.Request).FirstOrDefault(l => l.LiquidationID == liquidationId)
            ?? throw new BusinessException("Liquidation record not found.");
        Guard.SameOrg(liq.OrgID);

        if (expectedUpdatedAt is DateTime exp && Math.Abs((liq.UpdatedAt - exp).TotalSeconds) > 1.0)
            throw new BusinessException("Record Changed: This liquidation was recently modified. Refresh before reviewing.");
        if (liq.Status != "Submitted")
            throw new BusinessException($"Only Submitted liquidations can be reviewed (current: {liq.Status}).");

        var prev = liq.Status;
        liq.Status = verify ? "Verified" : "Returned for Revision";
        liq.ReviewedBy = Session.UserID;
        liq.ReviewedDate = DateTime.Today;
        liq.ReviewerRemarks = string.IsNullOrWhiteSpace(remarks) ? (verify ? "Verified complete" : null) : remarks;
        Audit.WriteChange(db, verify ? "Approve" : "Return", "ExpenseLiquidations", liq.LiquidationID,
            $"{(verify ? "Verified" : "Returned")} liquidation {liq.LiquidationNo} ({liq.Request?.RequestNo}; Unused {Fmt.Peso(liq.UnusedAmount)} — {liq.ReturnMethod})",
            prev, liq.Status, remarks);
        db.SaveChanges();
        tx.Commit();
    }
}

// =====================================================================================
//  UNIFIED FINANCIAL TRANSACTION LEDGER & RECONCILIATION
// =====================================================================================
public static class FinancialLedgerService
{
    public record LedgerEntry(DateTime EntryDate, string EntryType, string ReferenceNo, string ProgramName,
        string PartyName, decimal SignedAmount, string Status, string ActorName, string Notes, string SyncStatus = "Synced")
    {
        public string DateText => Fmt.Date(EntryDate);
        public string AmountText => (SignedAmount >= 0 ? "+" : "-") + Fmt.Peso(Math.Abs(SignedAmount));
        public string StorageText => SyncStatus == "Synced" ? "Cloud Synced" : "Saved Offline (Pending Sync)";
    }

    public record LedgerResult(decimal OpeningBalance, decimal TotalInflow, decimal TotalAllocated,
        decimal TotalDisbursed, decimal TotalLiquidationReturns, decimal NetCashRemaining, List<LedgerEntry> Entries);

    public static LedgerResult GetLedger(DateTime? from = null, DateTime? to = null, int? programId = null, string? entryType = null, string? search = null)
    {
        Guard.Require(Permission.ViewFinancialLedger);
        using var db = Db.Open();

        var entries = new List<LedgerEntry>();

        var donations = db.Donations.AsNoTracking()
            .Include(d => d.Donor).Include(d => d.DesignatedProgram).Include(d => d.RecordedByUser).ToList();
        foreach (var d in donations)
        {
            if (programId is int pid && pid > 0 && d.DesignatedProgramID != pid) continue;
            bool voided = d.Status == "Voided";
            entries.Add(new LedgerEntry(
                d.DonationDate,
                voided ? "Void" : "Donation",
                d.ReferenceNo,
                d.DesignatedProgram?.ProgramName ?? "General Pool",
                d.Donor?.DonorName ?? "-",
                voided ? -d.Amount : d.Amount,
                d.Status,
                d.RecordedByUser?.FullName ?? "-",
                voided ? $"Voided: {d.VoidReason}" : $"{d.Classification} cash gift{(string.IsNullOrWhiteSpace(d.Remarks) ? "" : $" — {d.Remarks}")}",
                d.SyncStatus));
        }

        var allocs = db.FundAllocations.AsNoTracking()
            .Include(a => a.Donation).Include(a => a.Program).Include(a => a.AllocatedByUser).ToList();
        foreach (var a in allocs)
        {
            if (programId is int pid && pid > 0 && a.ProgramID != pid) continue;
            bool rev = a.Status == "Reversed";
            entries.Add(new LedgerEntry(
                a.AllocationDate,
                rev ? "Reversal" : "Allocation",
                a.Donation?.ReferenceNo ?? $"AL-{a.AllocationID:0000}",
                a.Program?.ProgramName ?? "-",
                a.AllocationType == "Auto" ? "Restricted Auto-Assign" : "General Fund Transfer",
                rev ? -a.AllocatedAmount : a.AllocatedAmount,
                a.Status,
                a.AllocatedByUser?.FullName ?? "-",
                rev ? $"Reversed: {a.ReverseReason}" : $"{a.AllocationType} allocation to program",
                a.SyncStatus));
        }

        var disbs = db.Disbursements.AsNoTracking()
            .Include(x => x.Request).ThenInclude(r => r!.Program)
            .Include(x => x.Request).ThenInclude(r => r!.RequestedByUser)
            .Include(x => x.ReleasedByUser).ToList();
        foreach (var x in disbs)
        {
            if (programId is int pid && pid > 0 && x.Request?.ProgramID != pid) continue;
            entries.Add(new LedgerEntry(
                x.DisbursementDate,
                "Disbursement",
                x.VoucherNo,
                x.Request?.Program?.ProgramName ?? "-",
                x.PayeeName ?? x.Request?.RequestedByUser?.FullName ?? "-",
                -x.Amount,
                x.IsPartial ? "Partially Disbursed" : "Disbursed",
                x.ReleasedByUser?.FullName ?? "-",
                $"{x.Request?.RequestNo ?? "-"} via {x.PaymentMethod}{(string.IsNullOrWhiteSpace(x.PaymentReference) ? "" : $" #{x.PaymentReference}")}{(string.IsNullOrWhiteSpace(x.Remarks) ? "" : $" — {x.Remarks}")}",
                x.SyncStatus));
        }

        var liqs = db.ExpenseLiquidations.AsNoTracking()
            .Include(l => l.Request).ThenInclude(r => r!.Program)
            .Include(l => l.SubmittedByUser)
            .Where(l => l.Status == "Verified" && l.ReturnMethod == "Returned to Fund" && l.UnusedAmount > 0)
            .ToList();
        foreach (var l in liqs)
        {
            if (programId is int pid && pid > 0 && l.Request?.ProgramID != pid) continue;
            entries.Add(new LedgerEntry(
                l.ReviewedDate ?? l.DateSubmitted,
                "Liquidation Return",
                l.LiquidationNo,
                l.Request?.Program?.ProgramName ?? "-",
                l.SubmittedByUser?.FullName ?? "-",
                l.UnusedAmount,
                "Verified",
                l.SubmittedByUser?.FullName ?? "-",
                $"Unused cash returned from {l.Request?.RequestNo ?? "-"} (Spent {Fmt.Peso(l.ActualSpent)} of {Fmt.Peso(l.DisbursedAmount)})",
                l.SyncStatus));
        }

        IEnumerable<LedgerEntry> q = entries;
        if (from is DateTime f) q = q.Where(e => e.EntryDate.Date >= f.Date);
        if (to is DateTime t) q = q.Where(e => e.EntryDate.Date <= t.Date);
        if (!string.IsNullOrEmpty(entryType) && entryType != "All")
            q = q.Where(e => e.EntryType == entryType);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            q = q.Where(e => e.ReferenceNo.ToLower().Contains(s) || e.ProgramName.ToLower().Contains(s) ||
                             e.PartyName.ToLower().Contains(s) || e.Notes.ToLower().Contains(s) || e.ActorName.ToLower().Contains(s));
        }

        decimal opening = from is DateTime fs
            ? entries.Where(e => e.EntryDate.Date < fs.Date && e.EntryType is "Donation" or "Disbursement" or "Liquidation Return")
                     .Sum(e => e.SignedAmount)
            : 0m;
        var finalList = q.OrderByDescending(e => e.EntryDate).ThenBy(e => e.ReferenceNo).ToList();
        decimal totalInflow = entries.Where(e => e.EntryType == "Donation").Sum(e => e.SignedAmount);
        decimal totalAlloc = entries.Where(e => e.EntryType == "Allocation").Sum(e => e.SignedAmount);
        decimal totalDisb = entries.Where(e => e.EntryType == "Disbursement").Sum(e => Math.Abs(e.SignedAmount));
        decimal totalLiqRet = entries.Where(e => e.EntryType == "Liquidation Return").Sum(e => e.SignedAmount);
        return new LedgerResult(opening, totalInflow, totalAlloc, totalDisb, totalLiqRet, totalInflow - totalDisb + totalLiqRet, finalList);
    }
}

public static class ReconciliationService
{
    public record ReconciliationReport(
        decimal TotalRecordedDonations,
        decimal TotalAllocatedActive,
        decimal UnallocatedGeneralPool,
        decimal TotalGrossDisbursed,
        decimal VerifiedLiquidationReturns,
        decimal NetDisbursedOutflow,
        decimal SumProgramFundBalances,
        decimal ExpectedClosingCash,
        decimal Variance,
        bool IsReconciled,
        int UnliquidatedCount);

    public static ReconciliationReport Reconcile()
    {
        Guard.Require(Permission.ViewReconciliation);
        using var db = Db.Open();

        decimal totalDonations = db.Donations.AsNoTracking().Where(d => d.Status == "Recorded").Select(d => d.Amount).ToList().Sum();
        decimal unallocGeneral = Funds.UnallocatedAll(db)
            .Where(kv => db.Donations.AsNoTracking().Where(d => d.DonationID == kv.Key).Select(d => d.Classification).FirstOrDefault() == "General")
            .Sum(kv => kv.Value);
        decimal activeAllocs = db.FundAllocations.AsNoTracking().Where(a => a.Status == "Active").Select(a => a.AllocatedAmount).ToList().Sum();
        decimal grossDisb = db.Disbursements.AsNoTracking().Select(d => d.Amount).ToList().Sum();
        decimal liqReturns = db.ExpenseLiquidations.AsNoTracking()
            .Where(l => l.Status == "Verified" && l.ReturnMethod == "Returned to Fund")
            .Select(l => l.UnusedAmount).ToList().Sum();

        var balances = Funds.Balances(db);
        decimal sumFundBal = balances.Sum(b => b.FundBalance);
        decimal expectedCash = decimal.Round(totalDonations - grossDisb + liqReturns, 2);
        decimal poolPlusPrograms = decimal.Round(unallocGeneral + sumFundBal, 2);
        decimal variance = decimal.Round(expectedCash - poolPlusPrograms, 2);

        var disbursedReqIds = db.ExpenseRequests.AsNoTracking().Where(r => r.Status == "Disbursed" || r.Status == "Partially Disbursed").Select(r => r.RequestID).ToList();
        var verifiedIds = db.ExpenseLiquidations.AsNoTracking().Where(l => l.Status == "Verified").Select(l => l.RequestID).ToHashSet();
        int unliquidated = disbursedReqIds.Count(id => !verifiedIds.Contains(id));

        return new ReconciliationReport(
            totalDonations, activeAllocs, unallocGeneral, grossDisb, liqReturns,
            grossDisb - liqReturns, sumFundBal, expectedCash, variance, variance == 0m, unliquidated);
    }
}
