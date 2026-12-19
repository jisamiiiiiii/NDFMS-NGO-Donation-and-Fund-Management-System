using Microsoft.EntityFrameworkCore;
using NDFMS.Models;
using NDFMS.Services;

namespace NDFMS.Data.Repositories;

/// <summary>
/// Centralized data-access repository base enforcing tenant-scoped Local SQLite contexts.
/// Views and Controllers never execute ad-hoc SQL queries directly.
/// </summary>
public abstract class TenantRepositoryBase : IDisposable
{
    protected readonly AppDbContext Context;
    protected TenantRepositoryBase(AppDbContext? existing = null, bool unfiltered = false)
        => Context = existing ?? (unfiltered ? Db.Unfiltered() : Db.Open());

    public int SaveChanges() => Context.SaveChanges();
    public void Dispose() => Context.Dispose();
}

public sealed class OrganizationRepository() : TenantRepositoryBase(unfiltered: true)
{
    public List<Organization> GetAll()
        => Context.Organizations.AsNoTracking().OrderBy(o => o.OrgName).ToList();

    public Organization? Find(int orgId) => Context.Organizations.Find(orgId);
}

public sealed class DonorRepository : TenantRepositoryBase
{
    public IQueryable<Donor> Query(bool includeInactive = true)
    {
        var q = Context.Donors.AsNoTracking();
        return includeInactive ? q : q.Where(d => d.Status == "Active");
    }

    public Donor? Find(int id) => Context.Donors.Find(id);
}

public sealed class ProgramRepository : TenantRepositoryBase
{
    public IQueryable<Models.Program> Query(bool activeOnly = false)
    {
        var q = Context.Programs.AsNoTracking();
        return activeOnly ? q.Where(p => p.Status == "Active") : q;
    }

    public Models.Program? Find(int id) => Context.Programs.Find(id);
}

public sealed class DonationRepository : TenantRepositoryBase
{
    public IQueryable<Donation> QueryWithDetails()
        => Context.Donations.AsNoTracking()
            .Include(d => d.Donor)
            .Include(d => d.DesignatedProgram)
            .Include(d => d.RecordedByUser);

    public Donation? Find(int id) => Context.Donations.Find(id);
}

public sealed class AllocationRepository : TenantRepositoryBase
{
    public IQueryable<FundAllocation> QueryWithDetails()
        => Context.FundAllocations.AsNoTracking()
            .Include(a => a.Donation).ThenInclude(d => d!.Donor)
            .Include(a => a.Program)
            .Include(a => a.AllocatedByUser);

    public FundAllocation? Find(int id) => Context.FundAllocations.Find(id);
}

public sealed class ExpenseRepository : TenantRepositoryBase
{
    public IQueryable<ExpenseRequest> QueryRequestsWithDetails()
        => Context.ExpenseRequests.AsNoTracking()
            .Include(r => r.Program)
            .Include(r => r.Category)
            .Include(r => r.RequestedByUser);

    public IQueryable<Disbursement> QueryDisbursementsWithDetails()
        => Context.Disbursements.AsNoTracking()
            .Include(d => d.Request).ThenInclude(r => r!.Program)
            .Include(d => d.Request).ThenInclude(r => r!.Category)
            .Include(d => d.Request).ThenInclude(r => r!.RequestedByUser)
            .Include(d => d.ReleasedByUser);

    public ExpenseRequest? FindRequest(int id) => Context.ExpenseRequests.Find(id);
}

public sealed class LiquidationRepository : TenantRepositoryBase
{
    public IQueryable<ExpenseLiquidation> QueryWithDetails()
        => Context.ExpenseLiquidations.AsNoTracking()
            .Include(l => l.Request).ThenInclude(r => r!.Program)
            .Include(l => l.Request).ThenInclude(r => r!.Category)
            .Include(l => l.SubmittedByUser)
            .Include(l => l.ReviewedByUser);

    public ExpenseLiquidation? Find(int id) => Context.ExpenseLiquidations.Find(id);
}
