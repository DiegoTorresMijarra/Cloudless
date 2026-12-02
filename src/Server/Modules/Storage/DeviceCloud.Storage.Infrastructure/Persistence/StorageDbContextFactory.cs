using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> to create migrations; it never connects. From the repository root:
/// <c>dotnet dotnet-ef migrations add NAME -p src/Server/Modules/Storage/DeviceCloud.Storage.Infrastructure -o Persistence/Migrations</c>.
/// </summary>
internal sealed class StorageDbContextFactory : IDesignTimeDbContextFactory<StorageDbContext>
{
    public StorageDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only",
                n => n.MigrationsHistoryTable(StorageDbContext.MigrationsHistoryTable, StorageDbContext.Schema))
            .Options;
        return new StorageDbContext(options);
    }
}
