using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> to create migrations; it never connects. From the repository root:
/// <c>dotnet dotnet-ef migrations add NAME -p src/Server/Modules/Audit/DeviceCloud.Audit.Infrastructure -o Persistence/Migrations</c>.
/// </summary>
internal sealed class AuditDbContextFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only",
                n => n.MigrationsHistoryTable(AuditDbContext.MigrationsHistoryTable, AuditDbContext.Schema))
            .Options;
        return new AuditDbContext(options);
    }
}
