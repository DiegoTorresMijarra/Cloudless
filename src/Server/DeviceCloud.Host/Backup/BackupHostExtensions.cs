using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Backup.Infrastructure.Settings;

namespace DeviceCloud.Host.Backup;

public static class BackupHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Backup:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Backup settings (issue 0106): section <c>Backup</c> (environment variables <c>Backup__...</c>), validated at startup.
    /// With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence and applies the migrations at startup unless
    /// <c>Backup:ApplyMigrationsOnStartup</c> is false; without it the Host still runs (same decision as Storage and Identity).
    /// </summary>
    public static WebApplicationBuilder AddBackupModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddBackupModule();
        builder.Services.Configure<BackupOptions>(builder.Configuration.GetSection(BackupOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddBackupPersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<BackupMigrationHostedService>();
        return builder;
    }
}

/// <summary>Applies the Backup migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class BackupMigrationHostedService(BackupMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
