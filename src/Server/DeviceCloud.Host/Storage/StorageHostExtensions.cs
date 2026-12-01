using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Settings;

namespace DeviceCloud.Host.Storage;

public static class StorageHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Storage:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Storage settings (issue 0043): section <c>Storage</c> (environment variables <c>Storage__...</c>),
    /// validated at startup. With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence (issue 0044) and applies
    /// the migrations at startup unless <c>Storage:ApplyMigrationsOnStartup</c> is false; without it, images and tests that
    /// run the Host without a database keep working (same decision as Identity).
    /// </summary>
    public static WebApplicationBuilder AddStorageModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddStorageModule();
        builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddStoragePersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<StorageMigrationHostedService>();
        return builder;
    }
}

/// <summary>Applies the Storage migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class StorageMigrationHostedService(StorageMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
