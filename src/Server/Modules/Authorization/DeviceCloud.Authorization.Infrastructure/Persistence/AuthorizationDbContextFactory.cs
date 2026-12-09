using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> to create migrations; it never connects. From the repository root:
/// <c>dotnet dotnet-ef migrations add NAME -p src/Server/Modules/Authorization/DeviceCloud.Authorization.Infrastructure -o Persistence/Migrations</c>.
/// </summary>
internal sealed class AuthorizationDbContextFactory : IDesignTimeDbContextFactory<AuthorizationDbContext>
{
    public AuthorizationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AuthorizationDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only",
                n => n.MigrationsHistoryTable(AuthorizationDbContext.MigrationsHistoryTable, AuthorizationDbContext.Schema))
            .Options;
        return new AuthorizationDbContext(options);
    }
}
