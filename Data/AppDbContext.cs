using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NDFMS.Models;
using System.IO;
using System.Text.Json;

namespace NDFMS.Data;

public static class AppConfig
{
    const string DefaultCloudConnection =
        "Data Source=VIVOBOOK;Initial Catalog=NDFMS_db;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=5";

    /// <summary>Reads SQL Server connection string from appsettings.json, falling back to default local instance.</summary>
    public static string CloudConnection
    {
        get
        {
            try
            {
                var cfgPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (File.Exists(cfgPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                    if (doc.RootElement.TryGetProperty("ConnectionStrings", out var cs) &&
                        cs.TryGetProperty("CloudConnection", out var cc) &&
                        !string.IsNullOrWhiteSpace(cc.GetString()))
                    {
                        return cc.GetString()!;
                    }
                }
            }
            catch { /* use default */ }
            return DefaultCloudConnection;
        }
    }

    public static string DataFolder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NDFMS");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SnapshotFolder
    {
        get
        {
            var dir = Path.Combine(DataFolder, "Snapshots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string AttachmentsFolder
    {
        get
        {
            var dir = Path.Combine(DataFolder, "Attachments");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Local database (SQLite).</summary>
    public static string LocalDbPath => Path.Combine(DataFolder, "ndfms_local.db");
}

public enum DbMode { Local, Cloud }

public class AppDbContext : DbContext
{
    public DbMode Mode { get; }
    /// <summary>Tenant filter. null = no filter (Super Admin / sync engine).</summary>
    public int? TenantId { get; }
    /// <summary>When true, SaveChanges does not stamp UpdatedAt/SyncStatus (used by the sync engine).</summary>
    public bool RawSave { get; set; }
    /// <summary>Callback raised whenever local application data changes so online/offline sync status updates.</summary>
    public static Action? OnLocalDataChanged { get; set; }

    public AppDbContext(DbMode mode = DbMode.Local, int? tenantId = null)
    {
        Mode = mode;
        TenantId = tenantId;
    }

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SyncLog> SyncLogs => Set<SyncLog>();
    public DbSet<Donor> Donors => Set<Donor>();
    public DbSet<Donation> Donations => Set<Donation>();
    public DbSet<Models.Program> Programs => Set<Models.Program>();
    public DbSet<FundAllocation> FundAllocations => Set<FundAllocation>();
    public DbSet<Disbursement> Disbursements => Set<Disbursement>();
    public DbSet<ProgramCoordinator> ProgramCoordinators => Set<ProgramCoordinator>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<ExpenseRequest> ExpenseRequests => Set<ExpenseRequest>();
    public DbSet<ExpenseApproval> ExpenseApprovals => Set<ExpenseApproval>();
    public DbSet<ExpenseLiquidation> ExpenseLiquidations => Set<ExpenseLiquidation>();
    public DbSet<ThresholdHistory> ThresholdHistories => Set<ThresholdHistory>();
    public DbSet<SyncQueueItem> SyncQueue => Set<SyncQueueItem>();
    public DbSet<ProcessedSyncOp> ProcessedSyncOps => Set<ProcessedSyncOp>();
    public DbSet<BackupHistoryRecord> BackupHistory => Set<BackupHistoryRecord>();
    public DbSet<SchemaMetadata> SchemaMetadata => Set<SchemaMetadata>();

    protected override void OnConfiguring(DbContextOptionsBuilder o)
    {
        if (Mode == DbMode.Local) o.UseSqlite($"Data Source={AppConfig.LocalDbPath}");
        else o.UseSqlServer(AppConfig.CloudConnection, s =>
        {
            s.CommandTimeout(30);
            s.EnableRetryOnFailure(2, TimeSpan.FromSeconds(3), null);
        });
        o.ReplaceService<IModelCacheKeyFactory, ModeCacheKeyFactory>();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder cb)
    {
        // Money is Decimal(12,2) in PHP
        cb.Properties<decimal>().HavePrecision(12, 2);
    }

    protected override void OnModelCreating(ModelBuilder mb)
    {
        // Relationships
        mb.Entity<User>().HasOne(u => u.Organization).WithMany().HasForeignKey(u => u.OrgID);
        mb.Entity<User>().HasOne(u => u.Role).WithMany().HasForeignKey(u => u.RoleID);
        mb.Entity<AuditLog>().HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserID);
        mb.Entity<AuditLog>().HasOne(a => a.Organization).WithMany().HasForeignKey(a => a.OrgID);
        mb.Entity<SyncLog>().HasOne(a => a.StartedByUser).WithMany().HasForeignKey(a => a.StartedBy);
        mb.Entity<SyncLog>().HasOne(a => a.Organization).WithMany().HasForeignKey(a => a.OrgID);
        mb.Entity<Donor>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<Donation>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<Donation>().HasOne(d => d.Donor).WithMany().HasForeignKey(d => d.DonorID);
        mb.Entity<Donation>().HasOne(d => d.DesignatedProgram).WithMany().HasForeignKey(d => d.DesignatedProgramID);
        mb.Entity<Donation>().HasOne(d => d.RecordedByUser).WithMany().HasForeignKey(d => d.RecordedBy);
        mb.Entity<Models.Program>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<FundAllocation>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<FundAllocation>().HasOne(a => a.Donation).WithMany().HasForeignKey(a => a.DonationID);
        mb.Entity<FundAllocation>().HasOne(a => a.Program).WithMany().HasForeignKey(a => a.ProgramID);
        mb.Entity<FundAllocation>().HasOne(a => a.AllocatedByUser).WithMany().HasForeignKey(a => a.AllocatedBy);
        mb.Entity<Disbursement>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<Disbursement>().HasOne(d => d.Request).WithMany().HasForeignKey(d => d.RequestID);
        mb.Entity<Disbursement>().HasOne(d => d.ReleasedByUser).WithMany().HasForeignKey(d => d.ReleasedBy);
        mb.Entity<ProgramCoordinator>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<ProgramCoordinator>().HasOne(p => p.Program).WithMany().HasForeignKey(p => p.ProgramID);
        mb.Entity<ProgramCoordinator>().HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserID);
        mb.Entity<ProgramCoordinator>().HasOne(p => p.AssignedByUser).WithMany().HasForeignKey(p => p.AssignedBy);
        mb.Entity<ExpenseCategory>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<ExpenseRequest>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<ExpenseRequest>().HasOne(r => r.Program).WithMany().HasForeignKey(r => r.ProgramID);
        mb.Entity<ExpenseRequest>().HasOne(r => r.Category).WithMany().HasForeignKey(r => r.CategoryID);
        mb.Entity<ExpenseRequest>().HasOne(r => r.RequestedByUser).WithMany().HasForeignKey(r => r.RequestedBy);
        mb.Entity<ExpenseApproval>().HasOne<Organization>().WithMany().HasForeignKey(d => d.OrgID);
        mb.Entity<ExpenseApproval>().HasOne(a => a.Request).WithMany().HasForeignKey(a => a.RequestID);
        mb.Entity<ExpenseApproval>().HasOne(a => a.Approver).WithMany().HasForeignKey(a => a.ApproverID);
        mb.Entity<ExpenseLiquidation>().HasOne<Organization>().WithMany().HasForeignKey(l => l.OrgID);
        mb.Entity<ExpenseLiquidation>().HasOne(l => l.Request).WithMany().HasForeignKey(l => l.RequestID);
        mb.Entity<ExpenseLiquidation>().HasOne(l => l.SubmittedByUser).WithMany().HasForeignKey(l => l.SubmittedBy);
        mb.Entity<ExpenseLiquidation>().HasOne(l => l.ReviewedByUser).WithMany().HasForeignKey(l => l.ReviewedBy);
        mb.Entity<ThresholdHistory>().HasOne(t => t.Organization).WithMany().HasForeignKey(t => t.OrgID);
        mb.Entity<ThresholdHistory>().HasOne(t => t.ChangedByUser).WithMany().HasForeignKey(t => t.ChangedBy);

        // Unique constraints & performance indexes
        mb.Entity<User>().HasIndex(u => u.UserName).IsUnique();
        mb.Entity<Donation>().HasIndex(d => new { d.OrgID, d.ReferenceNo }).IsUnique();
        mb.Entity<Donation>().HasIndex(d => new { d.OrgID, d.DonationDate, d.Status });
        mb.Entity<ExpenseRequest>().HasIndex(d => new { d.OrgID, d.RequestNo }).IsUnique();
        mb.Entity<ExpenseRequest>().HasIndex(d => new { d.OrgID, d.ProgramID, d.Status });
        mb.Entity<Models.Program>().HasIndex(d => new { d.OrgID, d.ProgramCode }).IsUnique();
        mb.Entity<FundAllocation>().HasIndex(a => new { a.OrgID, a.ProgramID, a.Status });
        mb.Entity<Disbursement>().HasIndex(d => d.RequestID);
        mb.Entity<Disbursement>().HasIndex(d => new { d.OrgID, d.VoucherNo }).IsUnique();
        mb.Entity<ExpenseApproval>().HasIndex(a => new { a.RequestID, a.ApproverID }).IsUnique();
        mb.Entity<ExpenseApproval>().HasIndex(a => new { a.RequestID, a.StepNo }).IsUnique();
        mb.Entity<ExpenseLiquidation>().HasIndex(l => l.RequestID).IsUnique();
        mb.Entity<ExpenseLiquidation>().HasIndex(l => new { l.OrgID, l.LiquidationNo }).IsUnique();
        mb.Entity<SyncQueueItem>().HasIndex(q => q.OperationGuid).IsUnique();
        mb.Entity<ProcessedSyncOp>().HasIndex(p => p.OperationGuid).IsUnique();

        // CHECK constraints
        mb.Entity<Donation>().ToTable(t =>
        {
            t.HasCheckConstraint("CK_Donations_Amount", "Amount > 0");
            t.HasCheckConstraint("CK_Donations_Restricted", "Classification <> 'Restricted' OR DesignatedProgramID IS NOT NULL");
        });
        mb.Entity<FundAllocation>().ToTable(t => t.HasCheckConstraint("CK_FundAllocations_Amount", "AllocatedAmount > 0"));
        mb.Entity<ExpenseRequest>().ToTable(t =>
        {
            t.HasCheckConstraint("CK_ExpenseRequests_Amount", "Amount > 0");
            t.HasCheckConstraint("CK_ExpenseRequests_RequiredApprovals", "RequiredApprovals IN (1, 2)");
        });
        mb.Entity<Disbursement>().ToTable(t => t.HasCheckConstraint("CK_Disbursements_Amount", "Amount > 0"));
        mb.Entity<ExpenseLiquidation>().ToTable(t =>
        {
            t.HasCheckConstraint("CK_ExpenseLiquidations_Disbursed", "DisbursedAmount > 0");
            t.HasCheckConstraint("CK_ExpenseLiquidations_Spent", "ActualSpent >= 0");
            t.HasCheckConstraint("CK_ExpenseLiquidations_Unused", "UnusedAmount >= 0");
        });

        // GlobalID unique for every synced table
        foreach (var t in mb.Model.GetEntityTypes().Where(t => typeof(SyncEntity).IsAssignableFrom(t.ClrType)).ToList())
            mb.Entity(t.ClrType).HasIndex(nameof(SyncEntity.GlobalID)).IsUnique();

        // No cascade delete (money records are never deleted)
        foreach (var fk in mb.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;

        // Seeded, fixed role list
        mb.Entity<Role>().HasData(
            new Role { RoleID = 1, RoleName = "Super Admin", HierarchyLevel = 1, Description = "Creates NGOs and their Administrators; views system-wide audit and sync logs." },
            new Role { RoleID = 2, RoleName = "Administrator", HierarchyLevel = 2, Description = "Manages the NGO's users, coordinator assignment, approval threshold, categories, audit, sync and backup." },
            new Role { RoleID = 3, RoleName = "Finance Officer", HierarchyLevel = 3, Description = "Manages donors, donations, programs, allocations, disbursements and reports." },
            new Role { RoleID = 4, RoleName = "Approving Officer", HierarchyLevel = 3, Description = "Reviews, approves or rejects expense requests." },
            new Role { RoleID = 5, RoleName = "Program Coordinator", HierarchyLevel = 4, Description = "Submits and tracks expense requests for assigned programs." });

        // Multi-tenant filter: one OrgID filter on every query
        mb.Entity<Donor>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<Donation>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<Models.Program>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<FundAllocation>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<Disbursement>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ProgramCoordinator>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ExpenseCategory>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ExpenseRequest>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ExpenseApproval>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ExpenseLiquidation>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<ThresholdHistory>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<User>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<AuditLog>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);
        mb.Entity<SyncLog>().HasQueryFilter(e => TenantId == null || e.OrgID == TenantId);

        // Cloud copy keeps the same integer IDs; rows are matched by GlobalID
        if (Mode == DbMode.Cloud)
        {
            foreach (var t in mb.Model.GetEntityTypes().ToList())
            {
                var pk = t.FindPrimaryKey()!.Properties[0];
                mb.Entity(t.ClrType).Property(pk.Name).ValueGeneratedNever();
            }
        }
    }

    public override int SaveChanges()
    {
        if (!RawSave)
        {
            var queuedOps = new List<SyncQueueItem>();
            foreach (var e in ChangeTracker.Entries<SyncEntity>())
            {
                if (e.State == EntityState.Added || e.State == EntityState.Modified)
                {
                    var isAdd = e.State == EntityState.Added;
                    if (isAdd) e.Entity.CreatedAt = DateTime.Now;
                    e.Entity.UpdatedAt = DateTime.Now;
                    e.Entity.SyncStatus = Mode == DbMode.Local ? "Pending" : "Synced";

                    if (Mode == DbMode.Local)
                    {
                        int? oid = e.Entity is ITenantEntity te ? te.OrgID
                            : e.Entity is Organization org && org.OrgID > 0 ? org.OrgID
                            : e.Entity is User usr ? usr.OrgID
                            : null;
                        queuedOps.Add(new SyncQueueItem
                        {
                            OperationGuid = Guid.NewGuid(),
                            OrgID = oid,
                            EntityType = e.Metadata.ClrType.Name,
                            EntityGlobalID = e.Entity.GlobalID,
                            EntityKey = e.Entity.GlobalID.ToString("N")[..12],
                            OperationType = isAdd ? "Insert" : "Update",
                            SyncStatus = "Pending",
                            CreatedAt = DateTime.Now
                        });
                    }
                }
            }
            if (queuedOps.Count > 0)
                SyncQueue.AddRange(queuedOps);
        }
        // Audit rows cannot be edited or deleted (BR)
        if (ChangeTracker.Entries<AuditLog>().Any(e => e.State is EntityState.Modified or EntityState.Deleted) && !RawSave)
            throw new InvalidOperationException("Audit log entries cannot be edited or deleted.");
        var result = base.SaveChanges();
        if (Mode == DbMode.Local && !RawSave && result > 0)
        {
            try { OnLocalDataChanged?.Invoke(); } catch { }
        }
        return result;
    }
}

public class ModeCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
        => (context.GetType(), (context as AppDbContext)?.Mode ?? DbMode.Local, designTime);
}

public static class DbSchemaUpgrader
{
    /// <summary>Ensures database schema has all columns and v2 tables on both SQLite and SQL Server without losing data.</summary>
    public static void EnsureUpToDate(AppDbContext db)
    {
        db.Database.EnsureCreated();

        if (db.Mode == DbMode.Cloud)
        {
            db.Database.ExecuteSqlRaw("""
                IF COL_LENGTH('dbo.Organizations','Currency') IS NULL ALTER TABLE dbo.Organizations ADD Currency NVARCHAR(10) NOT NULL CONSTRAINT DF_Org_Currency DEFAULT 'PHP';
                IF COL_LENGTH('dbo.Organizations','TimeZoneLabel') IS NULL ALTER TABLE dbo.Organizations ADD TimeZoneLabel NVARCHAR(60) NOT NULL CONSTRAINT DF_Org_Tz DEFAULT 'Asia/Manila';
                IF COL_LENGTH('dbo.Organizations','FiscalYearStartMonth') IS NULL ALTER TABLE dbo.Organizations ADD FiscalYearStartMonth INT NOT NULL CONSTRAINT DF_Org_Fiscal DEFAULT 1;
                IF COL_LENGTH('dbo.Organizations','LowBalanceWarnPct') IS NULL ALTER TABLE dbo.Organizations ADD LowBalanceWarnPct DECIMAL(12,2) NOT NULL CONSTRAINT DF_Org_LowPct DEFAULT 15.00;
                IF COL_LENGTH('dbo.Organizations','RequireExpenseAttachment') IS NULL ALTER TABLE dbo.Organizations ADD RequireExpenseAttachment BIT NOT NULL CONSTRAINT DF_Org_ReqAtt DEFAULT 0;
                IF COL_LENGTH('dbo.Organizations','NormalSlaDays') IS NULL ALTER TABLE dbo.Organizations ADD NormalSlaDays INT NOT NULL CONSTRAINT DF_Org_Sla DEFAULT 3;

                IF COL_LENGTH('dbo.Users','ActivatedAt') IS NULL ALTER TABLE dbo.Users ADD ActivatedAt DATETIME2 NULL;
                IF COL_LENGTH('dbo.Users','InvitedByUserID') IS NULL ALTER TABLE dbo.Users ADD InvitedByUserID INT NULL;
                IF COL_LENGTH('dbo.Users','RecoveryToken') IS NULL ALTER TABLE dbo.Users ADD RecoveryToken NVARCHAR(64) NULL;
                IF COL_LENGTH('dbo.Users','RecoveryTokenExpiresAt') IS NULL ALTER TABLE dbo.Users ADD RecoveryTokenExpiresAt DATETIME2 NULL;

                IF COL_LENGTH('dbo.ExpenseCategories','Description') IS NULL ALTER TABLE dbo.ExpenseCategories ADD Description NVARCHAR(250) NULL;
                IF COL_LENGTH('dbo.ExpenseRequests','AttachmentName') IS NULL ALTER TABLE dbo.ExpenseRequests ADD AttachmentName NVARCHAR(200) NULL;
                IF COL_LENGTH('dbo.ExpenseRequests','AttachmentPath') IS NULL ALTER TABLE dbo.ExpenseRequests ADD AttachmentPath NVARCHAR(500) NULL;
                IF COL_LENGTH('dbo.ExpenseRequests','RevisionNotes') IS NULL ALTER TABLE dbo.ExpenseRequests ADD RevisionNotes NVARCHAR(500) NULL;

                IF COL_LENGTH('dbo.Disbursements','PaymentMethod') IS NULL ALTER TABLE dbo.Disbursements ADD PaymentMethod NVARCHAR(30) NOT NULL CONSTRAINT DF_Disb_Method DEFAULT 'Cash';
                IF COL_LENGTH('dbo.Disbursements','PaymentReference') IS NULL ALTER TABLE dbo.Disbursements ADD PaymentReference NVARCHAR(80) NULL;
                IF COL_LENGTH('dbo.Disbursements','PayeeName') IS NULL ALTER TABLE dbo.Disbursements ADD PayeeName NVARCHAR(120) NULL;
                IF COL_LENGTH('dbo.Disbursements','IsPartial') IS NULL ALTER TABLE dbo.Disbursements ADD IsPartial BIT NOT NULL CONSTRAINT DF_Disb_Partial DEFAULT 0;

                IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Disbursements') AND name = 'IX_Disbursements_RequestID' AND is_unique = 1)
                BEGIN
                    DROP INDEX IX_Disbursements_RequestID ON dbo.Disbursements;
                    CREATE INDEX IX_Disbursements_RequestID ON dbo.Disbursements(RequestID);
                END
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Disbursements') AND name = 'IX_Disbursements_OrgID_VoucherNo')
                BEGIN
                    CREATE UNIQUE INDEX IX_Disbursements_OrgID_VoucherNo ON dbo.Disbursements(OrgID, VoucherNo);
                END

                IF OBJECT_ID('dbo.ExpenseLiquidations','U') IS NULL
                CREATE TABLE dbo.ExpenseLiquidations (
                    LiquidationID INT NOT NULL PRIMARY KEY,
                    OrgID INT NOT NULL REFERENCES dbo.Organizations(OrgID),
                    RequestID INT NOT NULL REFERENCES dbo.ExpenseRequests(RequestID),
                    SubmittedBy INT NOT NULL REFERENCES dbo.Users(UserID),
                    ReviewedBy INT NULL REFERENCES dbo.Users(UserID),
                    LiquidationNo NVARCHAR(20) NOT NULL,
                    DisbursedAmount DECIMAL(12,2) NOT NULL,
                    ActualSpent DECIMAL(12,2) NOT NULL,
                    UnusedAmount DECIMAL(12,2) NOT NULL,
                    ReturnMethod NVARCHAR(50) NOT NULL DEFAULT 'Returned to Fund',
                    ExpenseBreakdown NVARCHAR(500) NULL,
                    SettlementNotes NVARCHAR(500) NULL,
                    ReceiptName NVARCHAR(200) NULL,
                    ReceiptPath NVARCHAR(500) NULL,
                    Status NVARCHAR(25) NOT NULL DEFAULT 'Submitted',
                    DateSubmitted DATETIME2 NOT NULL,
                    ReviewedDate DATETIME2 NULL,
                    ReviewerRemarks NVARCHAR(500) NULL,
                    GlobalID UNIQUEIDENTIFIER NOT NULL UNIQUE,
                    CreatedAt DATETIME2 NOT NULL,
                    UpdatedAt DATETIME2 NOT NULL,
                    SyncStatus NVARCHAR(10) NOT NULL DEFAULT 'Synced',
                    CONSTRAINT UQ_Liq_Request UNIQUE (RequestID),
                    CONSTRAINT UQ_Liq_OrgNo UNIQUE (OrgID, LiquidationNo)
                );

                IF OBJECT_ID('dbo.ThresholdHistories','U') IS NULL
                CREATE TABLE dbo.ThresholdHistories (
                    HistoryID INT NOT NULL PRIMARY KEY,
                    OrgID INT NOT NULL REFERENCES dbo.Organizations(OrgID),
                    ChangedBy INT NOT NULL REFERENCES dbo.Users(UserID),
                    OldThreshold DECIMAL(12,2) NOT NULL,
                    NewThreshold DECIMAL(12,2) NOT NULL,
                    Reason NVARCHAR(300) NOT NULL,
                    ChangedAt DATETIME2 NOT NULL,
                    GlobalID UNIQUEIDENTIFIER NOT NULL UNIQUE,
                    CreatedAt DATETIME2 NOT NULL,
                    UpdatedAt DATETIME2 NOT NULL,
                    SyncStatus NVARCHAR(10) NOT NULL DEFAULT 'Synced'
                );

                IF OBJECT_ID('dbo.SyncQueue','U') IS NULL
                CREATE TABLE dbo.SyncQueue (
                    QueueID INT NOT NULL PRIMARY KEY,
                    OperationGuid UNIQUEIDENTIFIER NOT NULL UNIQUE,
                    OrgID INT NULL,
                    EntityType NVARCHAR(50) NOT NULL,
                    EntityGlobalID UNIQUEIDENTIFIER NOT NULL,
                    EntityKey NVARCHAR(60) NOT NULL,
                    OperationType NVARCHAR(15) NOT NULL,
                    SyncStatus NVARCHAR(15) NOT NULL,
                    RetryCount INT NOT NULL DEFAULT 0,
                    NextRetryAt DATETIME2 NULL,
                    LastAttemptAt DATETIME2 NULL,
                    LastError NVARCHAR(500) NULL,
                    CreatedAt DATETIME2 NOT NULL
                );

                IF OBJECT_ID('dbo.ProcessedSyncOps','U') IS NULL
                CREATE TABLE dbo.ProcessedSyncOps (
                    OpID INT NOT NULL PRIMARY KEY,
                    OperationGuid UNIQUEIDENTIFIER NOT NULL UNIQUE,
                    TableName NVARCHAR(50) NOT NULL,
                    RecordKey NVARCHAR(60) NOT NULL,
                    ProcessedAt DATETIME2 NOT NULL
                );

                IF OBJECT_ID('dbo.BackupHistory','U') IS NULL
                CREATE TABLE dbo.BackupHistory (
                    BackupID INT NOT NULL PRIMARY KEY,
                    FileName NVARCHAR(200) NOT NULL,
                    DbType NVARCHAR(40) NOT NULL,
                    CreatedByUser NVARCHAR(120) NOT NULL,
                    SchemaVersion INT NOT NULL,
                    FileSizeBytes BIGINT NOT NULL,
                    Sha256Checksum NVARCHAR(64) NOT NULL,
                    VerificationResult NVARCHAR(250) NOT NULL,
                    Location NVARCHAR(500) NOT NULL,
                    Succeeded BIT NOT NULL DEFAULT 1,
                    CreatedAt DATETIME2 NOT NULL
                );

                IF OBJECT_ID('dbo.SchemaMetadata','U') IS NULL
                CREATE TABLE dbo.SchemaMetadata (
                    [Key] NVARCHAR(60) NOT NULL PRIMARY KEY,
                    Value NVARCHAR(200) NOT NULL,
                    UpdatedAt DATETIME2 NOT NULL
                );
                """);
            UpsertSchemaMetadata(db);
            return;
        }

        var conn = db.Database.GetDbConnection();
        bool openedHere = conn.State != System.Data.ConnectionState.Open;
        if (openedHere) conn.Open();
        try
        {
            HashSet<string> GetCols(string table)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"PRAGMA table_info({table});";
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    var name = rdr["name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(name)) set.Add(name);
                }
                return set;
            }

            void AddColIfMissing(HashSet<string> cols, string table, string col, string sqlDef)
            {
                if (!cols.Contains(col))
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {col} {sqlDef};";
                    cmd.ExecuteNonQuery();
                }
            }

            var orgCols = GetCols("Organizations");
            AddColIfMissing(orgCols, "Organizations", "Currency", "TEXT NOT NULL DEFAULT 'PHP'");
            AddColIfMissing(orgCols, "Organizations", "TimeZoneLabel", "TEXT NOT NULL DEFAULT 'Asia/Manila'");
            AddColIfMissing(orgCols, "Organizations", "FiscalYearStartMonth", "INTEGER NOT NULL DEFAULT 1");
            AddColIfMissing(orgCols, "Organizations", "LowBalanceWarnPct", "TEXT NOT NULL DEFAULT '15.00'");
            AddColIfMissing(orgCols, "Organizations", "RequireExpenseAttachment", "INTEGER NOT NULL DEFAULT 0");
            AddColIfMissing(orgCols, "Organizations", "NormalSlaDays", "INTEGER NOT NULL DEFAULT 3");

            var userCols = GetCols("Users");
            AddColIfMissing(userCols, "Users", "ActivatedAt", "TEXT NULL");
            AddColIfMissing(userCols, "Users", "InvitedByUserID", "INTEGER NULL");
            AddColIfMissing(userCols, "Users", "RecoveryToken", "TEXT NULL");
            AddColIfMissing(userCols, "Users", "RecoveryTokenExpiresAt", "TEXT NULL");

            var catCols = GetCols("ExpenseCategories");
            AddColIfMissing(catCols, "ExpenseCategories", "Description", "TEXT NULL");

            var reqCols = GetCols("ExpenseRequests");
            AddColIfMissing(reqCols, "ExpenseRequests", "AttachmentName", "TEXT NULL");
            AddColIfMissing(reqCols, "ExpenseRequests", "AttachmentPath", "TEXT NULL");
            AddColIfMissing(reqCols, "ExpenseRequests", "RevisionNotes", "TEXT NULL");

            var disbCols = GetCols("Disbursements");
            AddColIfMissing(disbCols, "Disbursements", "PaymentMethod", "TEXT NOT NULL DEFAULT 'Cash'");
            AddColIfMissing(disbCols, "Disbursements", "PaymentReference", "TEXT NULL");
            AddColIfMissing(disbCols, "Disbursements", "PayeeName", "TEXT NULL");
            AddColIfMissing(disbCols, "Disbursements", "IsPartial", "INTEGER NOT NULL DEFAULT 0");

            db.Database.ExecuteSqlRaw("""
                DROP INDEX IF EXISTS IX_Disbursements_RequestID;
                CREATE INDEX IF NOT EXISTS IX_Disbursements_RequestID ON Disbursements(RequestID);
                CREATE UNIQUE INDEX IF NOT EXISTS IX_Disbursements_OrgID_VoucherNo ON Disbursements(OrgID, VoucherNo);

                CREATE TABLE IF NOT EXISTS ExpenseLiquidations (
                    LiquidationID INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrgID INTEGER NOT NULL REFERENCES Organizations(OrgID),
                    RequestID INTEGER NOT NULL REFERENCES ExpenseRequests(RequestID),
                    SubmittedBy INTEGER NOT NULL REFERENCES Users(UserID),
                    ReviewedBy INTEGER NULL REFERENCES Users(UserID),
                    LiquidationNo TEXT NOT NULL,
                    DisbursedAmount TEXT NOT NULL,
                    ActualSpent TEXT NOT NULL,
                    UnusedAmount TEXT NOT NULL,
                    ReturnMethod TEXT NOT NULL DEFAULT 'Returned to Fund',
                    ExpenseBreakdown TEXT NULL,
                    SettlementNotes TEXT NULL,
                    ReceiptName TEXT NULL,
                    ReceiptPath TEXT NULL,
                    Status TEXT NOT NULL DEFAULT 'Submitted',
                    DateSubmitted TEXT NOT NULL,
                    ReviewedDate TEXT NULL,
                    ReviewerRemarks TEXT NULL,
                    GlobalID TEXT NOT NULL UNIQUE,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    SyncStatus TEXT NOT NULL DEFAULT 'Pending'
                );
                CREATE UNIQUE INDEX IF NOT EXISTS IX_ExpenseLiquidations_RequestID ON ExpenseLiquidations(RequestID);
                CREATE UNIQUE INDEX IF NOT EXISTS IX_ExpenseLiquidations_OrgID_LiquidationNo ON ExpenseLiquidations(OrgID, LiquidationNo);

                CREATE TABLE IF NOT EXISTS ThresholdHistories (
                    HistoryID INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrgID INTEGER NOT NULL REFERENCES Organizations(OrgID),
                    ChangedBy INTEGER NOT NULL REFERENCES Users(UserID),
                    OldThreshold TEXT NOT NULL,
                    NewThreshold TEXT NOT NULL,
                    Reason TEXT NOT NULL,
                    ChangedAt TEXT NOT NULL,
                    GlobalID TEXT NOT NULL UNIQUE,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    SyncStatus TEXT NOT NULL DEFAULT 'Pending'
                );

                CREATE TABLE IF NOT EXISTS SyncQueue (
                    QueueID INTEGER PRIMARY KEY AUTOINCREMENT,
                    OperationGuid TEXT NOT NULL UNIQUE,
                    OrgID INTEGER NULL,
                    EntityType TEXT NOT NULL,
                    EntityGlobalID TEXT NOT NULL,
                    EntityKey TEXT NOT NULL,
                    OperationType TEXT NOT NULL,
                    SyncStatus TEXT NOT NULL,
                    RetryCount INTEGER NOT NULL DEFAULT 0,
                    NextRetryAt TEXT NULL,
                    LastAttemptAt TEXT NULL,
                    LastError TEXT NULL,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ProcessedSyncOps (
                    OpID INTEGER PRIMARY KEY AUTOINCREMENT,
                    OperationGuid TEXT NOT NULL UNIQUE,
                    TableName TEXT NOT NULL,
                    RecordKey TEXT NOT NULL,
                    ProcessedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS BackupHistory (
                    BackupID INTEGER PRIMARY KEY AUTOINCREMENT,
                    FileName TEXT NOT NULL,
                    DbType TEXT NOT NULL,
                    CreatedByUser TEXT NOT NULL,
                    SchemaVersion INTEGER NOT NULL,
                    FileSizeBytes INTEGER NOT NULL,
                    Sha256Checksum TEXT NOT NULL,
                    VerificationResult TEXT NOT NULL,
                    Location TEXT NOT NULL,
                    Succeeded INTEGER NOT NULL DEFAULT 1,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS SchemaMetadata (
                    "Key" TEXT PRIMARY KEY NOT NULL,
                    Value TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                PRAGMA foreign_keys = ON;
                """);
            UpsertSchemaMetadata(db);
        }
        finally
        {
            if (openedHere) conn.Close();
        }
    }

    static void UpsertSchemaMetadata(AppDbContext db)
    {
        try
        {
            var ver = db.SchemaMetadata.Find("SchemaVersion");
            if (ver == null)
                db.SchemaMetadata.Add(new SchemaMetadata { Key = "SchemaVersion", Value = SchemaInfo.CurrentSchemaVersion.ToString(), UpdatedAt = DateTime.Now });
            else
            {
                ver.Value = SchemaInfo.CurrentSchemaVersion.ToString();
                ver.UpdatedAt = DateTime.Now;
            }
            var app = db.SchemaMetadata.Find("AppVersion");
            if (app == null)
                db.SchemaMetadata.Add(new SchemaMetadata { Key = "AppVersion", Value = SchemaInfo.AppVersion, UpdatedAt = DateTime.Now });
            else
            {
                app.Value = SchemaInfo.AppVersion;
                app.UpdatedAt = DateTime.Now;
            }
            bool prevRaw = db.RawSave;
            db.RawSave = true;
            db.SaveChanges();
            db.RawSave = prevRaw;
        }
        catch { }
    }
}
