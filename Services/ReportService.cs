using Microsoft.EntityFrameworkCore;
using NDFMS.Data;
using NDFMS.Models;

namespace NDFMS.Services;

public static class ReportService
{
    public record DonationSummaryRow(string ReferenceNo, string Date, string Donor, string Classification, string Program, decimal Amount, decimal Unallocated, string Status);
    public record AllocationReportRow(string Date, string ReferenceNo, string Program, string Type, decimal AllocatedAmount, string Status, string AllocatedBy);
    public record ApprovedExpenseRow(string RequestNo, string Date, string Program, string Category, string RequestedBy, decimal Amount, string Status, string VoucherNo);
    public record RemainingBalanceRow(string ProgramCode, string ProgramName, string Status, decimal Allocated, decimal Disbursed, decimal FundBalance, decimal Committed, decimal AvailableBalance);

    public static List<DonationSummaryRow> DonationSummary(DateTime? from, DateTime? to)
    {
        Guard.Require(Permission.ViewReports);
        return DonationService.List(from, to)
            .Select(d => new DonationSummaryRow(d.ReferenceNo, d.DateText, d.DonorName, d.Classification,
                d.DesignatedProgramName, d.Amount, d.Unallocated, d.Status))
            .ToList();
    }

    public static List<AllocationReportRow> FundAllocation(DateTime? from, DateTime? to)
    {
        Guard.Require(Permission.ViewReports);
        var list = AllocationService.List();
        if (from is DateTime f) list = list.Where(a => a.AllocationDate >= f.Date).ToList();
        if (to is DateTime t) list = list.Where(a => a.AllocationDate <= t.Date).ToList();
        return list.Select(a => new AllocationReportRow(a.DateText, a.ReferenceNo, a.ProgramName, a.AllocationType,
            a.AllocatedAmount, a.Status, a.AllocatedByName)).ToList();
    }

    public static List<ApprovedExpenseRow> ApprovedExpenses(DateTime? from, DateTime? to)
    {
        Guard.Require(Permission.ViewReports);
        var list = ExpenseService.List()
            .Where(r => r.Status is "Approved" or "Partially Disbursed" or "Disbursed");
        if (from is DateTime f) list = list.Where(r => r.DateRequested >= f.Date);
        if (to is DateTime t) list = list.Where(r => r.DateRequested <= t.Date);
        return list.Select(r => new ApprovedExpenseRow(r.RequestNo, r.DateText, r.ProgramName, r.CategoryName,
            r.RequestedByName, r.Amount, r.Status, string.IsNullOrEmpty(r.VoucherNo) ? "-" : r.VoucherNo)).ToList();
    }

    public static List<RemainingBalanceRow> RemainingBalances()
    {
        Guard.Require(Permission.ViewReports);
        return ProgramService.ListWithBalances()
            .Select(p => new RemainingBalanceRow(p.ProgramCode, p.ProgramName, p.Status,
                p.Allocated, p.Disbursed, p.FundBalance, p.Committed, p.AvailableBalance))
            .ToList();
    }
}
