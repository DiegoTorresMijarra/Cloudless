using Microsoft.Extensions.DependencyInjection;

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

public sealed class BackupMigrator
{
    public Task MigrateAsync(CancellationToken ct) => throw new NotImplementedException();
}

public static class BackupPersistenceModule
{
    public static IServiceCollection AddBackupPersistence(this IServiceCollection services, Action<BackupPersistenceOptions> configure) =>
        throw new NotImplementedException();
}
