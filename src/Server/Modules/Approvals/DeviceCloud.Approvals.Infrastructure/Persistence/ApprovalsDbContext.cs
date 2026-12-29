using DeviceCloud.Approvals.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>The <c>approvals</c> schema (approvals.md section 2). Only this module reads or writes these tables.</summary>
public sealed class ApprovalsDbContext(DbContextOptions<ApprovalsDbContext> options) : DbContext(options)
{
    public const string Schema = "approvals";
    public const string MigrationsHistoryTable = "__ef_migrations_history";
    internal const string PendingDuplicateIndex = "ix_approval_requests_pending_duplicate";

    public DbSet<ApprovalRequest> Requests => Set<ApprovalRequest>();

    internal DbSet<ConfirmationNonce> Nonces => Set<ConfirmationNonce>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // jsonb does not keep the text: what is read is canonicalized again, so that it still hashes to ParamsHash.
        var canonical = new ValueConverter<string, string>(v => v, v => CanonicalJson.Canonicalize(v));

        modelBuilder.Entity<ApprovalRequest>(e =>
        {
            e.ToTable("approval_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Ignore(x => x.Targets);
            e.Property(x => x.OwnerUserId);
            e.Property(x => x.RequesterKind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.RequesterCredentialId);
            e.Property(x => x.RequesterSessionId);
            e.Property(x => x.ClientId);
            e.Property(x => x.RequesterLabel);
            e.Property(x => x.Operation);
            e.Property(x => x.ParamsJson).HasColumnType("jsonb").HasConversion(canonical);
            e.Property(x => x.ParamsHash).HasColumnType("char(64)");
            e.Property(x => x.TargetsJson).HasColumnType("jsonb").HasConversion(canonical);
            e.Property(x => x.TargetNodeIds);
            e.Property(x => x.Summary);
            e.Property(x => x.AiTextJson).HasColumnType("jsonb").HasConversion(canonical!);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CreatedAt);
            e.Property(x => x.ExpiresAt);
            e.Property(x => x.DecidedAt);
            e.Property(x => x.DecidedByUserId);
            e.Property(x => x.DecidedSessionId);
            e.Property(x => x.ExecutingSince);
            e.Property(x => x.ExecutingInstanceId);
            e.Property(x => x.FinishedAt);
            e.Property(x => x.ResultJson).HasColumnType("jsonb").HasConversion(canonical!);
            e.Property(x => x.FailureCode);
            e.Property(x => x.McpCallId);
            e.Property(x => x.Version);
            e.Property(x => x.DecidedBySuperadmin);
            e.Property(x => x.OwnerAcknowledgedAt);
            e.Property(x => x.Reauthenticated);
            e.Property(x => x.DeliveredAsTask);

            e.HasIndex(x => new { x.RequesterCredentialId, x.Operation, x.ParamsHash })
                .IsUnique()
                .HasFilter($"\"Status\" = '{nameof(ApprovalStatus.Pending)}'")
                .HasDatabaseName(PendingDuplicateIndex);
            e.HasIndex(x => new { x.OwnerUserId, x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.Status, x.ExpiresAt });
            e.HasIndex(x => new { x.Status, x.ExecutingSince });
        });

        modelBuilder.Entity<ConfirmationNonce>(e =>
        {
            e.ToTable("confirmation_nonces");
            e.HasKey(x => x.Jti);
            e.Property(x => x.Jti).ValueGeneratedNever();
            e.Property(x => x.CredentialId);
            e.Property(x => x.ExpiresAt);
            e.HasIndex(x => x.ExpiresAt);
        });
    }
}

/// <summary>A confirmation token already redeemed.</summary>
internal sealed class ConfirmationNonce
{
    public Guid Jti { get; private set; }
    public Guid CredentialId { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
}

internal sealed class ApprovalsDbContextFactory : IDesignTimeDbContextFactory<ApprovalsDbContext>
{
    public ApprovalsDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ApprovalsDbContext>()
        .UseNpgsql("Host=localhost;Database=design_time_only",
            n => n.MigrationsHistoryTable(ApprovalsDbContext.MigrationsHistoryTable, ApprovalsDbContext.Schema))
        .Options);
}
