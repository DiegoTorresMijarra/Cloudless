using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceCloud.Adapters.Identity.OpenIddict.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c>; it never connects. From the repository root:
/// <c>dotnet dotnet-ef migrations add NAME -p src/Server/Adapters/DeviceCloud.Adapters.Identity.OpenIddict -o Persistence/Migrations --context OidcDbContext</c>.
/// </summary>
internal sealed class OidcDbContextFactory : IDesignTimeDbContextFactory<OidcDbContext>
{
    public OidcDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<OidcDbContext>();
        builder.UseNpgsql("Host=localhost;Database=design_time_only",
            n => n.MigrationsHistoryTable(OidcDbContext.MigrationsHistoryTable, OidcDbContext.Schema));
        builder.UseOpenIddict<Guid>();
        return new OidcDbContext(builder.Options);
    }
}
