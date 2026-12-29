using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>The <c>approvals</c> schema (approvals.md section 2). Only this module reads or writes these tables.</summary>
public sealed class ApprovalsDbContext(DbContextOptions<ApprovalsDbContext> options) : DbContext(options)
{
    public const string Schema = "approvals";
    public const string MigrationsHistoryTable = "__ef_migrations_history";
}
