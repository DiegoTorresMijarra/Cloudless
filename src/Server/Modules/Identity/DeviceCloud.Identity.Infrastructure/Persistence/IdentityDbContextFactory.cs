using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> to create migrations; it never connects. From the repository root:
/// <c>dotnet dotnet-ef migrations add NAME -p src/Server/Modules/Identity/DeviceCloud.Identity.Infrastructure -o Persistence/Migrations</c>.
/// </summary>
internal sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only",
                n => n.MigrationsHistoryTable(IdentityDbContext.MigrationsHistoryTable, IdentityDbContext.Schema))
            .Options;
        return new IdentityDbContext(options);
    }
}
