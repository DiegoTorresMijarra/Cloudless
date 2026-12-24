using DeviceCloud.Backup.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Backup.Infrastructure;

public sealed class BackupPersistenceOptions
{
    public string ConnectionString { get; set; } = "";
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

/// <summary>Test seam: called right after a lock is taken so a test can pause a transaction. Production registers <see cref="NoBackupLockHook"/>.</summary>
public interface IBackupLockHook
{
    Task AfterLockAsync(string point, string key, CancellationToken ct);
}

public static class BackupLockPoints
{
    public const string Device = "device";
    public const string Job = "job";
    public const string Run = "run";
    public const string Insert = "insert";
}

public sealed class NoBackupLockHook : IBackupLockHook
{
    public Task AfterLockAsync(string point, string key, CancellationToken ct) => Task.CompletedTask;
}

public sealed class BackupMigrator(IServiceScopeFactory scopes, BackupPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BackupDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Backup: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Backup:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}

public static class BackupPersistenceModule
{
    /// <summary>Registers the <c>backup</c> schema, its repositories, the unit of work and the maintenance lock.</summary>
    public static IServiceCollection AddBackupPersistence(this IServiceCollection services, Action<BackupPersistenceOptions> configure)
    {
        var options = new BackupPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Backup persistence needs a connection string (ConnectionStrings:DeviceCloud).");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IBackupLockHook, NoBackupLockHook>();
        services.AddDbContext<BackupDbContext>((sp, o) =>
        {
            o.UseNpgsql(options.ConnectionString, n => n.MigrationsHistoryTable(BackupDbContext.MigrationsHistoryTable, BackupDbContext.Schema));
            var interceptors = sp.GetServices<IInterceptor>().ToArray();
            if (interceptors.Length > 0) o.AddInterceptors(interceptors);
        });
        services.AddScoped<IBackupJobRepository, BackupJobRepository>();
        services.AddScoped<IBackupRunRepository, BackupRunRepository>();
        services.AddScoped<IRunPlanRepository, RunPlanRepository>();
        services.AddScoped<IPendingDeletionRepository, PendingDeletionRepository>();
        services.AddScoped<IDeviceBackupStateStore, DeviceBackupStateStore>();
        services.AddSingleton<IAgentHeaderDiagnostics, AgentHeaderDiagnostics>();
        services.AddScoped<IDeviceBackupSettingsStore, DeviceBackupSettingsStore>();
        services.AddScoped<IBackupUnitOfWork, BackupUnitOfWork>();
        services.AddScoped<IBackupDeviceLock, BackupDeviceLock>();
        services.AddScoped<IBackupMaintenanceRuns, BackupMaintenanceRuns>();
        services.AddSingleton<IBackupMaintenanceLock, BackupMaintenanceLock>();
        services.AddSingleton<BackupMigrator>();
        return services;
    }
}
