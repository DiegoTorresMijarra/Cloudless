using System.Collections.Concurrent;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Ingest.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest;

/// <summary>One PostgreSQL container for the Ingest persistence tests; every test gets its own migrated database.</summary>
public sealed class IngestDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public async Task<IngestTestDatabase> CreateAsync()
    {
        var name = $"ingest_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);

        var hook = new ScriptedIngestLockHook();
        var staging = new FakeStaging();
        var time = new FixedTime(IngestData.Now);
        var services = new ServiceCollection();
        services.AddSingleton<IIngestLockHook>(hook);
        services.AddSingleton<IUploadStagingStore>(staging);
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IIngestSettings>(new FixedIngestSettings(new IngestSettingsSnapshot
        {
            TransactionRetry = new IngestRetrySettings(3, TimeSpan.FromMilliseconds(10)),
        }));
        services.AddIngestPersistence(o => o.ConnectionString = ConnectionStringFor(name));
        services.AddScoped<IIngestUploads, IngestUploadsService>();
        services.AddScoped<IIngestQueries, IngestQueriesService>();
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IngestMigrator>().MigrateAsync(CancellationToken.None);
        return new IngestTestDatabase(provider, hook, staging, time, ConnectionStringFor(name));
    }
}

public sealed class IngestTestDatabase(ServiceProvider provider, ScriptedIngestLockHook hook, FakeStaging staging, FixedTime time, string connectionString) : IAsyncDisposable
{
    public ScriptedIngestLockHook Hook { get; } = hook;
    public FakeStaging Staging { get; } = staging;
    public FixedTime Time { get; } = time;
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
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default! : (T)value;
    }

    public Task ExecuteAsync(string sql) => ScalarAsyncOrNull(sql);

    private async Task ScalarAsyncOrNull(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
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

    /// <summary>Runs <paramref name="work"/> on a repository inside the unit of work (the test arranges a state the facades cannot reach yet).</summary>
    public async Task ArrangeAsync(Func<IUploadRepository, CancellationToken, Task> work)
    {
        await using var scope = Scope();
        var uow = scope.ServiceProvider.GetRequiredService<IIngestUnitOfWork>();
        var repo = scope.ServiceProvider.GetRequiredService<IUploadRepository>();
        await uow.ExecuteAsync<bool>(async ct => { await work(repo, ct); return true; }, CancellationToken.None);
    }
}

public sealed class ScriptedIngestLockHook : IIngestLockHook
{
    public Func<string, string, CancellationToken, Task>? OnLock { get; set; }

    public Task AfterLockAsync(string point, string key, CancellationToken ct) => OnLock?.Invoke(point, key, ct) ?? Task.CompletedTask;
}

public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FixedIngestSettings(IngestSettingsSnapshot snapshot) : IIngestSettings
{
    public IngestSettingsSnapshot Current { get; } = snapshot;
}

/// <summary>Minimal staging fake: the facade tests only create, check and delete entries.</summary>
public sealed class FakeStaging : IUploadStagingStore
{
    private readonly ConcurrentDictionary<string, byte> _keys = new();

    public bool Exists(string key) => _keys.ContainsKey(key);

    public Task CreateAsync(string key, CancellationToken ct) { _keys.TryAdd(key, 0); return Task.CompletedTask; }
    public Task<long> GetLengthAsync(string key, CancellationToken ct) => Task.FromResult(0L);
    public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => Task.FromResult(0L);
    public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream());
    public Task DeleteAsync(string key, CancellationToken ct) { _keys.TryRemove(key, out _); return Task.CompletedTask; }
    public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<StagingEntryInfo>>([]);
    public Task<long> GetAvailableBytesAsync(CancellationToken ct) => Task.FromResult(long.MaxValue);
    public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => Task.FromResult(new StagingCapacity(long.MaxValue / 2, long.MaxValue / 2));
}

internal static class IngestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public static UploadGrant Grant(Guid correlation, string key, Guid? device = null, Guid? reservation = null, long size = 100) =>
        new(key, correlation, device ?? Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "DCIM", $"{key}.jpg", $"/DCIM/{key}.JPG",
            new string('a', 64), size, Now.AddDays(-1), reservation, reservation is null ? 0 : size);
}
