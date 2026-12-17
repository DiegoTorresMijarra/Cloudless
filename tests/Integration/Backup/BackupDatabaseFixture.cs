using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Backup.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>One PostgreSQL container for the Backup persistence tests; every test gets its own migrated database.</summary>
public sealed class BackupDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public async Task<BackupTestDatabase> CreateAsync(Action<IServiceCollection>? customize = null, BackupRetrySettings? retry = null)
    {
        var name = $"backup_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);

        var hook = new ScriptedBackupLockHook();
        var commands = new CommandRecorder();
        var services = new ServiceCollection();
        services.AddSingleton<IBackupLockHook>(hook);
        services.AddSingleton<IInterceptor>(commands);
        services.AddSingleton<IBackupSettings>(new FixedBackupSettings(new BackupSettingsSnapshot
        {
            TransactionRetry = retry ?? new BackupRetrySettings(3, TimeSpan.FromMilliseconds(10)),
        }));
        customize?.Invoke(services);
        services.AddBackupPersistence(o => o.ConnectionString = ConnectionStringFor(name));
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<BackupMigrator>().MigrateAsync(CancellationToken.None);
        return new BackupTestDatabase(provider, hook, commands, ConnectionStringFor(name));
    }
}

public sealed class BackupTestDatabase(ServiceProvider provider, ScriptedBackupLockHook hook, CommandRecorder commands, string connectionString) : IAsyncDisposable
{
    public ScriptedBackupLockHook Hook { get; } = hook;
    public CommandRecorder Commands { get; } = commands;
    public string ConnectionString { get; } = connectionString;
    public ServiceProvider Provider { get; } = provider;

    public AsyncServiceScope Scope() => Provider.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Waits until a backend of this database is blocked on a lock (<c>wait_event_type = 'Lock'</c>); never a fixed delay.</summary>
    public async Task WaitForBlockedBackendAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(20); // polls pg_stat_activity; the condition is the server's, not a guess of time
        }
    }
}

public sealed class ScriptedBackupLockHook : IBackupLockHook
{
    public Func<string, string, CancellationToken, Task>? OnLock { get; set; }

    public Task AfterLockAsync(string point, string key, CancellationToken ct) => OnLock?.Invoke(point, key, ct) ?? Task.CompletedTask;
}

/// <summary>Records the text of every command EF sends (to count statements).</summary>
public sealed class CommandRecorder : DbCommandInterceptor
{
    private readonly List<string> _commands = [];

    public IReadOnlyList<string> Commands { get { lock (_commands) return [.. _commands]; } }

    public void Clear() { lock (_commands) _commands.Clear(); }

    private void Record(System.Data.Common.DbCommand command) { lock (_commands) _commands.Add(command.CommandText); }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
        CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}

internal sealed class FixedBackupSettings(BackupSettingsSnapshot snapshot) : IBackupSettings
{
    public BackupSettingsSnapshot Current { get; } = snapshot;
}

/// <summary>Builds and persists Jobs, Runs and plans through the repositories.</summary>
internal static class BackupData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    public static readonly UserId Owner = new(Guid.NewGuid());

    public static JobSource Source(string name, string? normalized = null) =>
        JobSource.Create(name, normalized ?? name.ToUpperInvariant(), $"/storage/{name}");

    public static BackupJob NewJob(string name = "Fotos", DeviceId? device = null, NodeId? deviceRoot = null, IReadOnlyList<JobSource>? sources = null) =>
        BackupJob.Create(new NewBackupJob(BackupJobId.New(), device ?? DeviceId.New(), Owner, name, name.ToUpperInvariant(), SpaceId.New(), NodeId.New(),
            deviceRoot ?? NodeId.New(), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None, sources ?? [Source("DCIM")], true, Owner, Now));

    public static BackupRun NewRun(BackupJob job, DateTimeOffset? now = null) =>
        BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, now ?? Now);

    public static async Task AddJobAsync(BackupTestDatabase db, BackupJob job)
    {
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupJobRepository>().AddAsync(job, CancellationToken.None);
    }

    public static BackupRunEntry Entry(BackupRunId run, BatchId batch, int i) => new()
    {
        RunId = run, EntryId = EntryId.New(), Seq = i, BatchId = batch, Kind = EntryKind.File, SourceName = "DCIM", RelativePath = $"2026/img{i:D5}.jpg",
        NormalizedKey = new NormalizedKey($"DCIM/2026/IMG{i:D5}.JPG"), Size = 100 + i, SourceMTime = Now, Sha256 = new string('a', 64),
        State = EntryState.Planned, UpdatedAt = Now,
    };

    public static BackupRunBatch Batch(BackupRunId run, BatchId batch, int entries) => new()
    {
        RunId = run, BatchId = batch, RequestHash = new string('b', 64), EntryCount = entries, DeletionCount = 0, ReceivedAt = Now, Response = "{}",
    };
}
