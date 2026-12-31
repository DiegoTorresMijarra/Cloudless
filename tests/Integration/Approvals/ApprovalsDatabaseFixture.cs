using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Approvals.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>One PostgreSQL container for the Approvals persistence tests; every test gets its own migrated database.</summary>
public sealed class ApprovalsDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public async Task<ApprovalsTestDatabase> CreateAsync()
    {
        var name = $"approvals_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);
        var connectionString = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = name }.ConnectionString;
        var database = new ApprovalsTestDatabase(connectionString);
        await database.Provider.GetRequiredService<ApprovalsMigrator>().MigrateAsync(CancellationToken.None);
        return database;
    }
}

public sealed class ApprovalsTestDatabase : IAsyncDisposable
{
    public ApprovalsTestDatabase(string connectionString)
    {
        ConnectionString = connectionString;
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTime(ApprovalData.Now));
        services.AddApprovalsPersistence(o => o.ConnectionString = connectionString);
        Provider = services.BuildServiceProvider();
    }

    public string ConnectionString { get; }
    public ServiceProvider Provider { get; }

    public AsyncServiceScope Scope() => Provider.CreateAsyncScope();

    public async Task<T> WithRepository<T>(Func<IApprovalRepository, Task<T>> work)
    {
        await using var scope = Scope();
        return await work(scope.ServiceProvider.GetRequiredService<IApprovalRepository>());
    }

    public Task<bool> AddAsync(ApprovalRequest request) => WithRepository(r => r.TryAddAsync(request, CancellationToken.None));

    public Task<ApprovalRequest?> GetAsync(Guid id) => WithRepository(r => r.GetAsync(id, CancellationToken.None));

    public Task<bool> TransitionAsync(Guid id, int version, ApprovalTransition transition) =>
        WithRepository(r => r.TryTransitionAsync(id, version, transition, CancellationToken.None));

    public async Task<bool> ConsumeAsync(Guid jti, DateTimeOffset? expiresAt = null)
    {
        await using var scope = Scope();
        return await scope.ServiceProvider.GetRequiredService<IConfirmationNonceStore>()
            .TryConsumeAsync(jti, ApprovalData.Credential, expiresAt ?? ApprovalData.Now.AddMinutes(5), CancellationToken.None);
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

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

internal static class ApprovalData
{
    public static readonly DateTimeOffset Now = new(2027, 1, 10, 10, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    public static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Credential = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Session = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid Instance = Guid.Parse("44444444-4444-4444-4444-444444444444");

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static ApprovalRequest Request(string node = "n1", Guid? owner = null, Guid? credential = null,
        string operation = "storage.trash_node", DateTimeOffset? createdAt = null) =>
        ApprovalRequest.Create(new NewApprovalRequest(
                owner ?? Owner, RequesterKind.Token, credential ?? Credential, "Asistente", operation,
                Json($$"""{"nodeId":"{{node}}"}"""), Json($$"""[{"id":"{{node}}","version":3}]"""), [Guid.NewGuid()], "Enviar a la papelera"),
            Lifetime, createdAt ?? Now);

    public static ApprovalTransition Approval(DateTimeOffset? at = null) =>
        Request().Approve(Owner, Session, Instance, true, at ?? Now.AddMinutes(1));

    public static ApprovalTransition Rejection(Guid? by = null) => Request().Reject(by ?? Owner, Session, Now.AddMinutes(1));
}
