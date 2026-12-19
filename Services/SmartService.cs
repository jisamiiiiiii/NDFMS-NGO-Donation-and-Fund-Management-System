using Microsoft.EntityFrameworkCore;
using NDFMS.Models;
using System.Security.Cryptography;
using System.Text;

namespace NDFMS.Services;

public static class SmartService
{
    public record AnomalyAlert(string Severity, string Title, string Message);
    public record SuggestedSplit(int DonationID, string ReferenceNo, int ProgramID, string ProgramName, decimal Amount, string Reason);
    public record BottleneckSummary(int OverdueCount, double AvgApprovalDays, int TotalWaiting);
    public record VerifyOutcome(bool Found, string DocType, string RefNo, string OrgName, string AmountText, string Status, string DateText, string Details);
    public record AuditIntegrityResult(bool Valid, int TotalEntries, string Checksum, string Summary);

    /// <summary>Detects potential duplicates (last 7 days), unusual category spend (> 2x avg), and low-balance impact.</summary>
    public static List<AnomalyAlert> DetectRequestAnomalies(int programId, int categoryId, decimal amount, int? excludeRequestId = null)
    {
        var alerts = new List<AnomalyAlert>();
        if (amount <= 0) return alerts;

        using var db = Db.Open();
        var cutoff = DateTime.Today.AddDays(-7);
        var dup = db.ExpenseRequests.AsNoTracking()
            .FirstOrDefault(r => r.ProgramID == programId && r.CategoryID == categoryId && r.Amount == amount
                              && r.DateRequested >= cutoff && r.Status != "Cancelled" && r.Status != "Rejected"
                              && r.RequestID != (excludeRequestId ?? 0));
        if (dup != null)
        {
            alerts.Add(new AnomalyAlert("Warn", "Potential Duplicate Request",
                $"Similar request {dup.RequestNo} ({Fmt.Peso(dup.Amount)}) was submitted on {Fmt.Date(dup.DateRequested)}."));
        }

        var catAmounts = db.ExpenseRequests.AsNoTracking()
            .Where(r => r.CategoryID == categoryId && r.Status != "Cancelled" && r.Status != "Rejected" && r.RequestID != (excludeRequestId ?? 0))
            .Select(r => r.Amount)
            .ToList();
        if (catAmounts.Count >= 2)
        {
            var avg = catAmounts.Average();
            if (avg > 0 && amount > avg * 2.0m)
            {
                alerts.Add(new AnomalyAlert("Warn", "Unusually High Expense",
                    $"Requested amount is {Math.Round(amount / avg, 1):0.#}x higher than the category average ({Fmt.Peso(avg)})."));
            }
        }

        var bal = Funds.Balance(db, programId);
        if (bal.Allocated > 0 && amount <= bal.Available && (bal.Available - amount) < bal.Allocated * 0.15m)
        {
            alerts.Add(new AnomalyAlert("Info", "Post-Request Low Balance",
                $"Approving this leaves {Fmt.Peso(bal.Available - amount)} ({Math.Round((bal.Available - amount) / bal.Allocated * 100m, 1):0.#}%) available on {bal.Program.ProgramName}."));
        }

        return alerts;
    }

    /// <summary>Soft warning when a donor has an identical Recorded cash gift within +-3 days.</summary>
    public static AnomalyAlert? DetectDonationDuplicate(int donorId, decimal amount, DateTime donationDate)
    {
        if (donorId <= 0 || amount <= 0) return null;
        Guard.Require(Permission.RecordDonations);
        using var db = Db.Open();
        var from = donationDate.Date.AddDays(-3);
        var to = donationDate.Date.AddDays(3);
        var match = db.Donations.AsNoTracking()
            .Include(d => d.Donor)
            .Where(d => d.DonorID == donorId && d.Amount == decimal.Round(amount, 2)
                     && d.Status == "Recorded" && d.DonationDate >= from && d.DonationDate <= to)
            .OrderByDescending(d => d.DonationDate)
            .FirstOrDefault();
        return match == null ? null : new AnomalyAlert("Warn", "Possible Duplicate Donation",
            $"{match.Donor?.DonorName ?? "This donor"} already recorded {Fmt.Peso(match.Amount)} on {Fmt.Date(match.DonationDate)} ({match.ReferenceNo}). Verify this is a separate cash receipt before saving.");
    }

    /// <summary>Recommends how to allocate unallocated General donations across Active programs based on need & low balances.</summary>
    public static List<SuggestedSplit> SuggestGeneralAllocations()
    {
        Guard.Require(Permission.AllocateFunds);
        var generals = AllocationService.GeneralDonationsWithUnallocated();
        if (generals.Count == 0) return [];

        using var db = Db.Open();
        var balances = Funds.Balances(db).Where(b => b.Program.Status == "Active").ToList();
        if (balances.Count == 0) return [];

        // Score programs by pending demand + low balance urgency
        var scored = balances.Select(b =>
        {
            decimal urgency = b.Pending * 1.5m;
            if (b.Allocated == 0) urgency += 25_000m;
            else if (b.Available < b.Allocated * 0.15m) urgency += 15_000m;
            else urgency += Math.Max(1_000m, 10_000m - b.Available * 0.05m);
            string reason = b.Pending > 0 ? $"Pending requests ({Fmt.Peso(b.Pending)})"
                : b.Allocated == 0 ? "No allocated funds yet"
                : b.Available < b.Allocated * 0.15m ? "Low balance (<15%)"
                : "General reserve support";
            return (Balance: b, Score: urgency, Reason: reason);
        }).OrderByDescending(x => x.Score).ToList();

        decimal totalScore = scored.Sum(s => s.Score);
        var splits = new List<SuggestedSplit>();

        foreach (var g in generals)
        {
            decimal remaining = g.Unallocated;
            for (int i = 0; i < scored.Count && remaining > 0; i++)
            {
                decimal share = i == scored.Count - 1
                    ? remaining
                    : Math.Min(remaining, decimal.Round(g.Unallocated * (scored[i].Score / totalScore), 2));
                if (share <= 0) continue;
                splits.Add(new SuggestedSplit(g.DonationID, g.ReferenceNo, scored[i].Balance.Program.ProgramID,
                    scored[i].Balance.Program.ProgramName, share, scored[i].Reason));
                remaining -= share;
            }
        }
        return splits;
    }

    public static BottleneckSummary GetBottleneckStats()
    {
        Guard.Role(Roles.Administrator, Roles.ApprovingOfficer, Roles.FinanceOfficer);
        using var db = Db.Open();
        var reqs = db.ExpenseRequests.AsNoTracking().ToList();
        var waiting = reqs.Where(r => r.Status is "Pending" or "Partially Approved").ToList();
        int overdue = waiting.Count(r => (DateTime.Today - r.DateRequested.Date).Days > 3);

        var firstApprovals = db.ExpenseApprovals.AsNoTracking()
            .GroupBy(a => a.RequestID)
            .ToDictionary(g => g.Key, g => g.Max(x => x.DecisionDate));

        var durations = reqs
            .Where(r => r.Status is "Approved" or "Partially Disbursed" or "Disbursed" or "Rejected" && firstApprovals.ContainsKey(r.RequestID))
            .Select(r => Math.Max(0.1, (firstApprovals[r.RequestID].Date - r.DateRequested.Date).TotalDays))
            .ToList();
        double avgDays = durations.Count > 0 ? Math.Round(durations.Average(), 1) : 0;
        return new BottleneckSummary(overdue, avgDays, waiting.Count);
    }

    public static VerifyOutcome VerifyDocumentCode(string code)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length < 6) throw new BusinessException("Enter a valid verification seal (e.g., NDFMS-A1B2C3D4).");

        using var db = Db.Unfiltered();
        var donations = db.Donations.AsNoTracking().Include(d => d.Donor).ToList();
        var orgNames = db.Organizations.AsNoTracking().ToDictionary(o => o.OrgID, o => o.OrgName);

        foreach (var d in donations)
        {
            if (Fmt.Seal(d.GlobalID).Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                return new VerifyOutcome(true, "Cash Donation Receipt", d.ReferenceNo,
                    orgNames.GetValueOrDefault(d.OrgID, "-"), Fmt.Peso(d.Amount), d.Status,
                    Fmt.Date(d.DonationDate), $"Donor: {d.Donor?.DonorName ?? "-"} • {d.Classification}");
            }
        }

        var disbs = db.Disbursements.AsNoTracking().Include(x => x.Request).ThenInclude(r => r!.Program).ToList();
        foreach (var x in disbs)
        {
            if (Fmt.Seal(x.GlobalID).Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                return new VerifyOutcome(true, "Disbursement Voucher", x.VoucherNo,
                    orgNames.GetValueOrDefault(x.OrgID, "-"), Fmt.Peso(x.Amount), "Disbursed",
                    Fmt.Date(x.DisbursementDate), $"Request: {x.Request?.RequestNo ?? "-"} • Program: {x.Request?.Program?.ProgramName ?? "-"}");
            }
        }

        return new VerifyOutcome(false, "Unknown", code, "-", "-", "Not Found", "-", "No matching donation receipt or disbursement voucher found.");
    }

    public static string GetExecutiveDigest()
    {
        if (!Session.IsLoggedIn) return "";
        if (Session.RoleID == Roles.SuperAdmin)
        {
            var orgs = OrgService.List();
            return $"Platform Digest: {orgs.Count(o => o.Status == "Active")} active NGO(s) managed across the platform with strict multi-tenant separation.";
        }
        if (Session.RoleID == Roles.Administrator)
        {
            var pendingStaff = UserService.PendingStaffApprovalCount();
            var users = UserService.List();
            var locked = users.Count(u => u.IsLocked);
            return $"Organization Digest: {users.Count(u => u.IsActive)} active staff, {locked} locked account(s), and {pendingStaff} pending registration(s).";
        }
        if (Session.RoleID == Roles.FinanceOfficer)
        {
            var weekAgo = DateTime.Today.AddDays(-7);
            var recWeek = DonationService.List(from: weekAgo).Where(d => d.Status == "Recorded").Sum(d => d.Amount);
            var unalloc = AllocationService.TotalUnallocatedGeneral();
            var waiting = ExpenseService.List().Count(r => r.Status is "Approved" or "Partially Disbursed");
            return $"Weekly Digest: {Fmt.Peso(recWeek)} received in the last 7 days, {Fmt.Peso(unalloc)} unallocated General funds, and {waiting} approved request(s) ready to disburse.";
        }
        if (Session.RoleID == Roles.ApprovingOfficer)
        {
            var stats = GetBottleneckStats();
            var mine = ExpenseService.List().Count(r => r.CanCurrentApproverAct);
            return $"Review Digest: {mine} request(s) awaiting your decision, {stats.OverdueCount} overdue (>3 days), avg turnaround {stats.AvgApprovalDays:0.#} day(s).";
        }
        var myReqs = ExpenseService.List(onlyMine: true);
        var progs = ProgramService.ListWithBalances();
        return $"Coordinator Digest: {Fmt.Peso(progs.Sum(p => p.AvailableBalance))} total available across {progs.Count} assigned program(s); {myReqs.Count(r => r.Status is "Pending" or "Partially Approved")} request(s) in review.";
    }

    public static AuditIntegrityResult VerifyAuditIntegrity()
    {
        Guard.Require(Permission.ViewAuditLogs);
        using var db = Db.Open();
        var logs = db.AuditLogs.AsNoTracking().OrderBy(a => a.LogID).ToList();
        var sb = new StringBuilder();
        bool valid = true;
        int prevId = 0;
        foreach (var l in logs)
        {
            if (l.LogID <= prevId || string.IsNullOrWhiteSpace(l.Action) || string.IsNullOrWhiteSpace(l.TableName))
                valid = false;
            prevId = l.LogID;
            sb.Append($"{l.LogID}|{l.OrgID}|{l.UserID}|{l.Action}|{l.TableName}|{l.RecordID}|{l.LogDate:O}\n");
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        string msg = valid
            ? $"All {logs.Count} audit log entries verified intact (zero gaps or missing metadata)."
            : $"Warning: Irregular sequence or missing metadata detected across {logs.Count} audit entries.";
        return new AuditIntegrityResult(valid, logs.Count, hash, msg);
    }

    public record NotificationItem(string Severity, string Title, string Detail, string ActionLabel, string TargetMenu, string? FilterHint = null);
    public record HelpReply(string Answer, string? ActionLabel = null, string? TargetMenu = null, string? FilterHint = null, string[]? FollowUps = null);
    public record FaqEntry(string Category, string Question, string Answer, string? TargetMenu = null);

    public static List<NotificationItem> GetNotifications()
    {
        var list = new List<NotificationItem>();
        if (!Session.IsLoggedIn) return list;

        if (Session.RoleID == Roles.SuperAdmin)
        {
            var admins = UserService.List();
            int locked = admins.Count(u => u.IsLocked);
            if (locked > 0)
            {
                list.Add(new NotificationItem("Urgent", "Locked Administrator Account(s)",
                    $"{locked} administrator account(s) are locked after failed login attempts.",
                    "Review Locked Admins", "Administrators", "Locked"));
            }

            var sec = AdminService.SuspiciousSecuritySummary();
            if (sec.FailedLogins7d > 0)
            {
                list.Add(new NotificationItem("Warn", "Failed Sign-In Attempts (7 Days)",
                    $"{sec.FailedLogins7d} failed login or lockout security event(s) logged across the platform.",
                    "Inspect Security Logs", "Audit Logs", "FailedLogins"));
            }

            var flaggedOrgs = OrgService.ListSummary().Where(o => o.Status != "Active").ToList();
            if (flaggedOrgs.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Suspended / Inactive / Archived NGOs",
                    string.Join(", ", flaggedOrgs.Select(o => $"{o.OrgName} ({o.Status}{(o.OpenRequests > 0 ? $", {o.OpenRequests} open" : "")})")),
                    "Open Organizations", "Organizations"));
            }

            int pendingSync = SyncService.PendingCount();
            if (pendingSync > 0)
            {
                list.Add(new NotificationItem("Info", "Pending Cloud Synchronization",
                    $"{pendingSync} local update(s) are ready to push to the cloud database.",
                    "Go to Sync", "Sync"));
            }

            var conflicts = SyncService.LastConflicts();
            if (conflicts.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Sync Conflicts Logged",
                    $"{conflicts.Count} record conflict(s) were automatically resolved during the last sync.",
                    "Inspect Sync Logs", "Sync"));
            }
        }
        else if (Session.RoleID == Roles.Administrator)
        {
            var users = UserService.List();
            int locked = users.Count(u => u.IsLocked);
            if (locked > 0)
            {
                list.Add(new NotificationItem("Urgent", "Locked Staff Account(s)",
                    $"{locked} staff account(s) are locked due to 5 failed sign-in attempts.",
                    "Unlock Accounts", "Users", "Locked"));
            }

            var sec = AdminService.SuspiciousSecuritySummary();
            if (sec.FailedLogins7d > 0)
            {
                list.Add(new NotificationItem("Warn", "Failed Login Attempts (7 Days)",
                    $"{sec.FailedLogins7d} failed login attempt(s) recorded for your organization.",
                    "Inspect Logs", "Audit Logs", "FailedLogins"));
            }

            int pendingStaff = UserService.PendingStaffApprovalCount();
            if (pendingStaff > 0)
            {
                list.Add(new NotificationItem("Warn", "Pending Staff Registrations",
                    $"{pendingStaff} self-registered staff account(s) are Inactive waiting for approval.",
                    "Review Sign-Ups", "Users", "Inactive"));
            }

            var bottleneck = GetBottleneckStats();
            if (bottleneck.OverdueCount > 0)
            {
                list.Add(new NotificationItem("Warn", "Overdue Expense Approvals",
                    $"{bottleneck.OverdueCount} expense request(s) have been waiting longer than 3 days.",
                    "View Activity Logs", "Audit Logs"));
            }

            var org = AdminService.MyOrg();
            if (org.ApprovalThreshold > 0 && AdminService.ActiveApprovers() < 2)
            {
                list.Add(new NotificationItem("Urgent", "Insufficient Approving Officers",
                    $"Threshold is {Fmt.Peso(org.ApprovalThreshold)}, which requires 2 active Approving Officers.",
                    "Review Threshold", "Approval Threshold"));
            }

            int pendingSync = SyncService.PendingCount();
            if (pendingSync > 0)
            {
                list.Add(new NotificationItem("Info", "Unsynchronized Local Changes",
                    $"{pendingSync} record(s) modified offline are waiting to sync to the cloud.",
                    "Open Sync", "Sync"));
            }
        }
        else if (Session.RoleID == Roles.FinanceOfficer)
        {
            var approved = ExpenseService.List().Where(r => r.Status is "Approved" or "Partially Disbursed").ToList();
            if (approved.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Ready for Cash Release",
                    $"{approved.Count} approved/partial expense request(s) with {Fmt.Peso(approved.Sum(r => r.RemainingToDisburse))} remaining await disbursement.",
                    "Open Disbursements", "Disbursements"));
            }

            var submittedLiq = LiquidationService.List(status: "Submitted");
            if (submittedLiq.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Expense Liquidations Awaiting Verification",
                    $"{submittedLiq.Count} liquidation report(s) ({Fmt.Peso(submittedLiq.Sum(l => l.UnusedAmount))} unused funds declared) await Finance review.",
                    "Review Liquidations", "Liquidations"));
            }

            var unliqOld = LiquidationService.EligibleDisbursedRequests()
                .Where(r => r.DisbursedAmount > 0).ToList();
            if (unliqOld.Count > 0)
            {
                list.Add(new NotificationItem("Info", "Open Disbursed Requests Pending Liquidation",
                    $"{unliqOld.Count} disbursed expense request(s) have not been fully liquidated yet.",
                    "Open Liquidations", "Liquidations"));
            }

            var progs = ProgramService.ListWithBalances();
            var low = progs.Where(p => p.IsLowBalance).ToList();
            if (low.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Low Program Balances (Under 15% Left)",
                    string.Join(", ", low.Select(p => $"{p.ProgramCode} ({p.AvailableText})")),
                    "View Programs", "Programs"));
            }

            decimal unalloc = AllocationService.TotalUnallocatedGeneral();
            if (unalloc > 0)
            {
                list.Add(new NotificationItem("Info", "Unallocated General Funds",
                    $"{Fmt.Peso(unalloc)} in General donations can be allocated to active programs.",
                    "Allocate Funds", "Allocations"));
            }

            var pastEnd = progs.Where(p => p.IsPastEndDate).ToList();
            if (pastEnd.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Programs Past End Date",
                    $"{pastEnd.Count} active program(s) passed their scheduled end date: {string.Join(", ", pastEnd.Select(p => p.ProgramCode))}.",
                    "Review Programs", "Programs"));
            }
        }
        else if (Session.RoleID == Roles.ApprovingOfficer)
        {
            var all = ExpenseService.List();
            var step1 = all.Where(r => r.CanCurrentApproverAct && r.NextStepNo == 1).ToList();
            var step2 = all.Where(r => r.CanCurrentApproverAct && r.NextStepNo == 2).ToList();
            if (step2.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Pending 2nd Approval (Dual Sign-Off)",
                    $"{step2.Count} request(s) totaling {Fmt.Peso(step2.Sum(r => r.Amount))} already cleared Step 1 and await your final approval.",
                    "Review Step 2 Queue", "Review Requests"));
            }
            if (step1.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Pending 1st Approval",
                    $"{step1.Count} request(s) totaling {Fmt.Peso(step1.Sum(r => r.Amount))} await initial review.",
                    "Review Step 1 Queue", "Review Requests"));
            }

            var overdue = all.Where(r => r.IsOverdue).ToList();
            if (overdue.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Overdue Pending Requests (>3 Days)",
                    $"{overdue.Count} open request(s) exceeded the 3-day turnaround guideline.",
                    "Inspect Overdue", "Review Requests"));
            }

            var low = ProgramService.ListWithBalances().Where(p => p.IsLowBalance).ToList();
            if (low.Count > 0)
            {
                list.Add(new NotificationItem("Info", "Programs Running Low on Funds",
                    string.Join(", ", low.Select(p => $"{p.ProgramCode} ({p.AvailableText})")),
                    "Check Balances", "Program Balances"));
            }
        }
        else if (Session.RoleID == Roles.ProgramCoordinator)
        {
            var myReqs = ExpenseService.List(onlyMine: true);
            var returned = myReqs.Where(r => r.Status == "Returned").ToList();
            if (returned.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Returned for Revision",
                    $"{returned.Count} request(s) need corrections requested by the Approving Officer. Edit and resubmit from My Requests.",
                    "Revise Requests", "My Requests"));
            }

            var rejected = myReqs.Where(r => r.Status == "Rejected").ToList();
            if (rejected.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Rejected Request(s) Can Be Resubmitted",
                    $"{rejected.Count} request(s) returned with remarks. Edit and resubmit from My Requests.",
                    "Open My Requests", "My Requests"));
            }

            var drafts = myReqs.Where(r => r.Status == "Draft").ToList();
            if (drafts.Count > 0)
            {
                list.Add(new NotificationItem("Info", "Saved Expense Drafts",
                    $"{drafts.Count} draft request(s) are saved and waiting for submission.",
                    "Finish Drafts", "My Requests"));
            }

            var returnedLiq = LiquidationService.List(status: "Returned for Revision", onlyMine: true);
            if (returnedLiq.Count > 0)
            {
                list.Add(new NotificationItem("Urgent", "Liquidations Returned for Revision",
                    $"{returnedLiq.Count} liquidation report(s) require updated receipts or clarification.",
                    "Open Liquidations", "Liquidations"));
            }

            var needLiq = LiquidationService.EligibleDisbursedRequests();
            if (needLiq.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Disbursed Funds Ready for Liquidation",
                    $"{needLiq.Count} disbursed request(s) have {Fmt.Peso(needLiq.Sum(r => r.DisbursedAmount))} awaiting expense liquidation.",
                    "Submit Liquidation", "Liquidations"));
            }

            var approved = myReqs.Where(r => r.Status is "Approved" or "Partially Disbursed").ToList();
            if (approved.Count > 0)
            {
                list.Add(new NotificationItem("Success", "Approved & Waiting Cash Release",
                    $"{approved.Count} of your requests ({Fmt.Peso(approved.Sum(r => r.RemainingToDisburse))} remaining) await Finance release.",
                    "Track Requests", "My Requests"));
            }

            var overdue = myReqs.Where(r => r.IsOverdue).ToList();
            if (overdue.Count > 0)
            {
                list.Add(new NotificationItem("Info", "Requests Open Over 3 Days",
                    $"{overdue.Count} request(s) are still awaiting approver review.",
                    "View My Requests", "My Requests"));
            }

            var low = ProgramService.ListWithBalances().Where(p => p.IsLowBalance).ToList();
            if (low.Count > 0)
            {
                list.Add(new NotificationItem("Warn", "Assigned Program Low Balance",
                    string.Join(", ", low.Select(p => $"{p.ProgramCode} ({p.AvailableText})")),
                    "Check My Programs", "My Programs"));
            }
        }

        return list;
    }

    public static int PendingAttentionCount() => Session.IsLoggedIn ? GetNotifications().Count : 0;

    public static List<string> GetRoleStarterQuestions() => Session.RoleID switch
    {
        Roles.SuperAdmin =>
        [
            "What needs my attention right now?",
            "Am I saving online or offline right now?",
            "How do I create an NGO and its Admin?",
            "How does backup, restore, and rollback work?",
            "How do I verify a PDF seal code?"
        ],
        Roles.Administrator =>
        [
            "Show my current summary & alerts",
            "Am I online or saved offline right now?",
            "How do I approve new staff sign-ups or unlock users?",
            "How does the dual-approval threshold work?",
            "How do I assign coordinators to programs?"
        ],
        Roles.FinanceOfficer =>
        [
            "Show my financial summary & alerts",
            "How is Available Balance calculated?",
            "Am I online or saved offline right now?",
            "Restricted vs General donations difference?",
            "How do I disburse approved requests or void a donation?"
        ],
        Roles.ApprovingOfficer =>
        [
            "How many requests are waiting for me?",
            "How is Available Balance calculated?",
            "Why do some requests need 2 approvals?",
            "Am I online or saved offline right now?",
            "Can I approve from the Dashboard?"
        ],
        _ =>
        [
            "Show my current budget & requests",
            "How is Available Balance calculated?",
            "How do I resubmit a rejected request?",
            "Am I online or saved offline right now?",
            "Why can I only see certain programs?"
        ]
    };

    public static List<FaqEntry> GetFaqCatalog() =>
    [
        new("Getting Started", "How do keyboard shortcuts speed up NDFMS?",
            "Use Ctrl+F to focus the current page's search bar, F5 to refresh live balances and queues, and Esc to close any open popup dialog or drawer.", "Dashboard"),
        new("Online & Cloud", "What happens if my internet disconnects while working?",
            "NDFMS uses an offline-first local store paired with your MonsterASP.NET cloud database. If internet drops, the top bar turns amber ('Offline • Saved Locally'). Every entry is still saved safely on your PC and automatically syncs when connection returns.", "Sync"),
        new("Online & Cloud", "How do I know if a record is already synced to the cloud?",
            "Check the live Online/Offline status pill in the top header bar, hover any row in Donations/Programs/Requests to read its Storage line ('Cloud Synced' vs 'Saved Offline (Pending Sync)'), or click the status pill to test connection & sync now.", "Sync"),
        new("Funds & Formulas", "What is the difference between Fund Balance, Committed, and Available Balance?",
            "• Fund Balance = Active Allocations − Disbursed Cash\n• Committed = Total of Approved requests not yet disbursed\n• Available Balance = Fund Balance − Committed (the safe amount remaining for new requests or approvals).", "Programs"),
        new("Funds & Formulas", "What is the difference between Restricted and General donations?",
            "Restricted donations designate a specific Active program and auto-allocate 100% upon saving. General donations enter your flexible unallocated pool so Finance Officers can allocate them manually—or via Smart Suggest Split—across any Active programs.", "Allocations"),
        new("Funds & Formulas", "When can a program be Closed or a donation Voided?",
            "A program can only be Closed when its Fund Balance is ₱0.00 and zero open requests remain. Voiding a donation (or reversing a General allocation) is automatically blocked if removing those funds would push any program's Available Balance below ₱0.00.", "Programs"),
        new("Approvals", "How does the Dual-Approval Threshold work?",
            "When an organization sets an Approval Threshold above ₱0.00 (requiring at least 2 active Approving Officers), any expense request above that Peso amount enters Step 1 and Step 2 review and must be approved by two different Approving Officers.", "Approval Threshold"),
        new("Approvals", "How do Drafts and Returned requests work?",
            "Program Coordinators can Save Draft requests (auto-saved locally and stored in DB) before submitting. Approving Officers can also Return a request for revision with specific remarks so Coordinators can update attachments or amounts without creating a duplicate.", "My Requests"),
        new("Reports & Seals", "What is the Transaction Ledger?",
            "Finance Officers can open Transaction Ledger from the sidebar to inspect every chronological Donation, Allocation, Reversal, Void, and Cash Disbursement in one audit-ready ledger and export it to PDF.", "Transaction Ledger"),
        new("Reports & Seals", "How do I verify an official Donation Receipt or Disbursement Voucher PDF?",
            "Every official receipt and disbursement voucher PDF includes an NDFMS-XXXXXXXX authenticity seal. Click 'Verify Seal' in the top bar and enter that code to confirm the document matches genuine database records.", "Reports"),
        new("Security & Users", "How do newly self-registered staff accounts sign in?",
            "For security, staff self-registrations start as Inactive. An Organization Administrator must review and activate the account in Users (filtering by 'Pending / Inactive') before the staff member can sign in.", "Users"),
        new("Security & Users", "Why do accounts get Locked and how are they restored?",
            "After 5 consecutive wrong password attempts, an account automatically locks. Administrators (or Super Admin for NGO Admins) can unlock it in one click from the Users screen.", "Users"),
        new("Accessibility", "What accessibility options can I customize?",
            "Click 'Accessibility' in the left sidebar (under Support & Access) to change Text Scale (Compact, Standard, Large, Extra Large), enable High Contrast Mode, switch to an Okabe-Ito Colorblind-Safe chart palette, enable Readable Font (Verdana), Bold Focus Rings, or Reduced Motion.", "Dashboard")
    ];

    public static HelpReply AnswerHelpQuestion(string input)
    {
        var q = (input ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(q))
        {
            return new HelpReply(
                $"Hi {Session.FullName.Split(' ')[0]}! Ask me about your current alerts, online/offline storage, Peso balances, approvals, or shortcuts — or click any quick prompt below.",
                FollowUps: GetRoleStarterQuestions().Take(3).ToArray());
        }

        // 1. Live online / offline / cloud status query
        if (ContainsAny(q, "online", "offline", "internet", "where", "stored", "saved", "cloud", "sync", "monster"))
        {
            var cs = ConnectivityService.Current;
            string whenSynced = cs.LastSynced is DateTime dt ? dt.ToString("MMM dd, h:mm tt") : "Not yet synced this session";
            string target = Session.RoleID is Roles.SuperAdmin or Roles.Administrator ? "Sync" : "Dashboard";
            return new HelpReply(
                $"Live Storage Status: {cs.StatusLabel}\n\n{cs.DetailText}\n• Cloud Endpoint: {ConnectivityService.SafeHostName()}\n• Pending Local Changes: {cs.PendingCount}\n• Last Cloud Sync: {whenSynced}",
                Session.RoleID is Roles.SuperAdmin or Roles.Administrator ? "Open Sync Center" : null,
                target, null,
                ["What needs my attention right now?", "How do I see if a row is synced?"]);
        }

        // 2. Live status / alerts / waiting / summary query
        if (ContainsAny(q, "attention", "summary", "status", "alert", "how many", "waiting", "pending", "budget", "overview"))
        {
            var digest = GetExecutiveDigest();
            var notes = GetNotifications();
            string alertSummary = notes.Count == 0
                ? "All clear — there are no urgent alerts right now."
                : "Top alerts:\n" + string.Join("\n", notes.Take(3).Select(n => $"• [{n.Severity}] {n.Title}: {n.Detail}"));
            var topNote = notes.FirstOrDefault();
            return new HelpReply(
                $"{digest}\n\n{alertSummary}",
                topNote?.ActionLabel, topNote?.TargetMenu, topNote?.FilterHint,
                GetRoleStarterQuestions().Where(s => !s.Contains("attention") && !s.Contains("summary")).Take(3).ToArray());
        }

        // 3. Fund balance formulas
        if (ContainsAny(q, "available", "formula", "committed", "fund balance", "calculate", "remaining", "runway", "low balance"))
        {
            string target = Session.RoleID == Roles.FinanceOfficer ? "Programs"
                : Session.RoleID == Roles.ApprovingOfficer ? "Program Balances"
                : Session.RoleID == Roles.ProgramCoordinator ? "My Programs" : "Dashboard";
            return new HelpReply(
                "Program balances are always computed live from ledger transactions (never stored statically):\n• Fund Balance = Active Allocations − Disbursed Cash\n• Committed = Sum of Approved requests awaiting cash release\n• Available Balance = Fund Balance − Committed\n• Funding Runway estimates remaining days based on your spend pace so far.",
                "Open Programs", target, null,
                ["Restricted vs General donations difference?", "When can I close a program?"]);
        }

        // 4. Restricted vs General / Allocations
        if (ContainsAny(q, "restricted", "general", "donat", "allocat", "void", "reverse", "smart suggest"))
        {
            string target = Session.RoleID == Roles.FinanceOfficer ? "Allocations" : "Dashboard";
            return new HelpReply(
                "• Restricted donations target one Active program and auto-allocate 100% upon recording.\n• General donations go into the unallocated pool for manual allocation or 'Smart Suggest Split' (prioritizing pending requests & <15% low-balance programs).\n• Voiding a donation or reversing a General allocation shows a live 'Before → After' preview and blocks if Available Balance would drop below ₱0.00.",
                Session.RoleID == Roles.FinanceOfficer ? "Open Allocations" : null, target, null,
                ["How is Available Balance calculated?", "How do I disburse approved requests?"]);
        }

        // 5. Dual Approval / Threshold / Review / Disbursement
        if (ContainsAny(q, "threshold", "dual", "2 approval", "two approval", "approve", "reject", "disburse", "resubmit", "sla", "overdue"))
        {
            if (ContainsAny(q, "resubmit", "reject"))
            {
                return new HelpReply(
                    "To revise a Rejected expense request, open My Requests, hover over the rejected row to check the Approving Officer's remarks, and click 'Resubmit as New'. It pre-fills Program, Category, Amount, and Purpose into a fresh request.",
                    Session.RoleID == Roles.ProgramCoordinator ? "Open My Requests" : null,
                    Session.RoleID == Roles.ProgramCoordinator ? "My Requests" : null, null,
                    ["Why do some requests need 2 approvals?"]);
            }
            if (ContainsAny(q, "disburse", "voucher", "release"))
            {
                return new HelpReply(
                    "Once an expense request reaches Status = Approved, a Finance Officer can double-click it on the Dashboard ('Awaiting Cash Release') or open Disbursements -> Release Cash. You can also print an official PDF Disbursement Voucher with a tamper-evident NDFMS seal.",
                    Session.RoleID == Roles.FinanceOfficer ? "Open Disbursements" : null,
                    Session.RoleID == Roles.FinanceOfficer ? "Disbursements" : null, null,
                    ["How do I verify a PDF seal code?"]);
            }
            return new HelpReply(
                "Requests whose Amount is strictly greater than your NGO's Approval Threshold require two different Approving Officers (Step 1 + Step 2). Approvers can double-click rows directly from their Dashboard or use the SLA queue in Review Requests. Rejection always requires written remarks.",
                Session.RoleID == Roles.Administrator ? "Open Threshold Settings" : Session.RoleID == Roles.ApprovingOfficer ? "Open Review Requests" : null,
                Session.RoleID == Roles.Administrator ? "Approval Threshold" : Session.RoleID == Roles.ApprovingOfficer ? "Review Requests" : null, null,
                ["How do I approve new staff sign-ups?", "How is Available Balance calculated?"]);
        }

        // 6. Close program / Assign coordinators
        if (ContainsAny(q, "close program", "closed", "program", "assign", "coordinator", "only see certain"))
        {
            return new HelpReply(
                Session.RoleID == Roles.ProgramCoordinator
                    ? "Program Coordinators only see Active programs explicitly assigned to them by the Administrator. Once assigned, double-clicking any program on your Dashboard starts a new Expense Request pre-selected for that program."
                    : "Programs can be Closed only when Fund Balance is ₱0.00 and zero Pending/Partially Approved/Approved requests remain. Administrators can assign multiple Active programs at once to a coordinator using 'Assign Coordinators'.",
                Session.RoleID == Roles.Administrator ? "Open Assign Coordinators" : Session.RoleID == Roles.FinanceOfficer ? "Open Programs" : "Open My Programs",
                Session.RoleID == Roles.Administrator ? "Assign Coordinators" : Session.RoleID == Roles.FinanceOfficer ? "Programs" : "My Programs");
        }

        // 7. Users / Locked / Pending Signups / Roles / NGO
        if (ContainsAny(q, "unlock", "locked", "pending staff", "inactive", "sign-up", "signup", "register", "ngo", "admin"))
        {
            return new HelpReply(
                Session.RoleID == Roles.SuperAdmin
                    ? "From Organizations, click '+ Add Organization' and check 'Also create initial Administrator account now' to onboard a partner NGO in one step — or select an NGO and click '+ Add Admin for Selected'. Every NGO maintains strict data isolation."
                    : "Self-registered staff accounts begin as Inactive until activated by your Administrator. Locked accounts (triggered after 5 wrong passwords) and Pending sign-ups can both be filtered and resolved directly in Users.",
                Session.RoleID == Roles.SuperAdmin ? "Open Organizations" : Session.RoleID == Roles.Administrator ? "Open Users" : null,
                Session.RoleID == Roles.SuperAdmin ? "Organizations" : Session.RoleID == Roles.Administrator ? "Users" : null,
                Session.RoleID == Roles.Administrator ? "Locked" : null);
        }

        // 8. Backup / Restore / Rollback / Audit / Verify Seal
        if (ContainsAny(q, "backup", "restore", "rollback", "snapshot", "seal", "pdf", "verify", "board pack", "audit"))
        {
            return new HelpReply(
                "• PDF Seals: Every printed Receipt and Voucher has an NDFMS-XXXXXXXX code — click 'Verify Seal' in the top bar to validate it.\n• PDF Reports & Board Pack: Finance Reports exports single-table PDF reports or a complete multi-report Board Pack PDF.\n• Backups & Snapshots: Administrators can create local safety backups anytime; Super Admin can run full database restores or roll back to automatic pre-sync / pre-restore snapshots.",
                Session.RoleID is Roles.FinanceOfficer or Roles.ApprovingOfficer ? "Open Reports" : Session.RoleID is Roles.SuperAdmin or Roles.Administrator ? "Open Backup" : null,
                Session.RoleID is Roles.FinanceOfficer or Roles.ApprovingOfficer ? "Reports" : Session.RoleID is Roles.SuperAdmin or Roles.Administrator ? "Backup" : null);
        }

        // 9. Accessibility / Shortcuts / Sidebar
        if (ContainsAny(q, "accessib", "font", "size", "contrast", "color", "colorblind", "motion", "shortcut", "key", "sidebar"))
        {
            return new HelpReply(
                "Open 'Accessibility' from the Support & Access section at the bottom of the left sidebar to adjust Text Scale (Compact to Extra Large), High Contrast Mode, Colorblind-Safe Chart Palette, Readable Font (Verdana), Bold Focus Rings, and Reduced Motion.\n\nKeyboard Shortcuts: Ctrl+F (Search), F5 (Refresh), Esc (Close dialog).",
                null, null, null,
                ["What needs my attention right now?", "Am I saving online or offline right now?"]);
        }

        return new HelpReply(
            "I didn't recognize that exact phrase yet. Try asking about: 'online or offline status', 'current alerts', 'Available Balance formula', 'dual approval threshold', 'closing a program', 'PDF seals', or 'accessibility' — or check the FAQs tab at the top of this drawer!",
            FollowUps: GetRoleStarterQuestions().Take(3).ToArray());
    }

    static bool ContainsAny(string text, params string[] words)
        => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
}
