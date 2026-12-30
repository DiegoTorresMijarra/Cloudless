using DeviceCloud.Integration.Tests.Identity;
using System.Text.Json;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure;
using DeviceCloud.Audit.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>One PostgreSQL container for the Audit tests; every test gets its own migrated database.</summary>
public sealed class AuditDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"audit_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var result = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, result.ExitCode);
        return ConnectionStringFor(name);
    }

    public async Task<AuditTestModule> CreateModuleAsync(bool migrate = true)
    {
        var connectionString = await CreateDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddAuditModule(o => o.ConnectionString = connectionString);
        var provider = services.BuildServiceProvider();
        if (migrate)
            await provider.GetRequiredService<AuditMigrator>().MigrateAsync(CancellationToken.None);
        return new AuditTestModule(provider, connectionString, logs);
    }
}

public sealed class AuditTestModule(ServiceProvider provider, string connectionString, CapturingLoggerProvider logs) : IAsyncDisposable
{
    public string ConnectionString { get; } = connectionString;
    public CapturingLoggerProvider Logs { get; } = logs;
    public IAuditLog Log => provider.GetRequiredService<IAuditLog>();

    public async Task<List<Dictionary<string, object?>>> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
            rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(i => reader.GetName(i), i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
        return rows;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync() => provider.DisposeAsync();
}

public sealed record CapturedLog(LogLevel Level, string Message, IReadOnlyDictionary<string, object?> State, Exception? Exception);

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<CapturedLog> _entries = [];

    public IReadOnlyList<CapturedLog> Entries
    {
        get { lock (_entries) return [.. _entries]; }
    }

    public ILogger CreateLogger(string categoryName) => new Capturing(this);

    public void Dispose() { }

    private sealed class Capturing(CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = (state as IEnumerable<KeyValuePair<string, object?>>)?.ToDictionary(p => p.Key, p => p.Value) ?? [];
            lock (owner._entries) owner._entries.Add(new CapturedLog(logLevel, formatter(state, exception), values, exception));
        }
    }
}

/// <summary>Issue 0020: the audit table in PostgreSQL (Testcontainers), failures that must not propagate, and the Host wiring.</summary>
public sealed class AuditPersistenceTests(AuditDatabaseFixture fixture) : IClassFixture<AuditDatabaseFixture>
{
    private static readonly DateTimeOffset At = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    // Escenario: registrar un evento
    [Fact]
    public async Task Records_an_event_with_action_outcome_source_address_and_date()
    {
        await using var module = await fixture.CreateModuleAsync();

        await module.Log.RecordAsync(new AuditRecord(At, AuditPrincipal.Anonymous, "identity.login.failed", AuditOutcome.Failed,
            null, null, new Dictionary<string, string> { ["reason"] = "bad_password" }, "203.0.113.7"), CancellationToken.None);

        var row = Assert.Single(await module.QueryAsync(
            "SELECT \"Id\", \"At\", \"PrincipalType\", \"PrincipalId\", \"Action\", \"NodeId\", \"Details\"::text AS details FROM audit.audit_entries"));
        Assert.Equal("identity.login.failed", row["Action"]);
        Assert.Equal("Anonymous", row["PrincipalType"]);
        Assert.Null(row["PrincipalId"]);
        Assert.Null(row["NodeId"]);
        Assert.NotEqual(Guid.Empty, (Guid)row["Id"]!);
        Assert.Equal(At, new DateTimeOffset((DateTime)row["At"]!, TimeSpan.Zero));
        using var details = JsonDocument.Parse((string)row["details"]!);
        Assert.Equal("Failed", details.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("203.0.113.7", details.RootElement.GetProperty("sourceAddress").GetString());
        Assert.Equal("bad_password", details.RootElement.GetProperty("data").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Records_the_principal_target_and_on_behalf_of_user()
    {
        await using var module = await fixture.CreateModuleAsync();
        var device = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var target = Guid.NewGuid();

        await module.Log.RecordAsync(new AuditRecord(At, AuditPrincipal.Device(device, owner), "identity.device.unlinked",
            AuditOutcome.Succeeded, null, target, new Dictionary<string, string> { ["revoke"] = "true" }, null), CancellationToken.None);

        var row = Assert.Single(await module.QueryAsync(
            "SELECT \"PrincipalType\", \"PrincipalId\", \"Details\"->>'targetId' AS target, \"Details\"->>'onBehalfOfUserId' AS owner FROM audit.audit_entries"));
        Assert.Equal("Device", row["PrincipalType"]);
        Assert.Equal(device, row["PrincipalId"]);
        Assert.Equal(target.ToString(), row["target"]);
        Assert.Equal(owner.ToString(), row["owner"]);
    }

    // Escenario: intento de registrar un secreto (nada se escribe)
    [Fact]
    public async Task A_secret_key_throws_and_nothing_is_written()
    {
        await using var module = await fixture.CreateModuleAsync();

        await Assert.ThrowsAsync<InvalidAuditRecordException>(() => module.Log.RecordAsync(
            new AuditRecord(At, AuditPrincipal.Anonymous, "identity.login.failed", AuditOutcome.Failed, null, null,
                new Dictionary<string, string> { ["password"] = "hunter2" }, null), CancellationToken.None));

        Assert.Empty(await module.QueryAsync("SELECT 1 FROM audit.audit_entries"));
        Assert.DoesNotContain(module.Logs.Entries, e => e.Message.StartsWith("Audit entry lost")); // a programming error is thrown, not swallowed and logged
    }

    // Escenario: fallo de la base de auditoría
    [Fact]
    public async Task A_storage_failure_does_not_propagate_and_logs_the_lost_action()
    {
        await using var module = await fixture.CreateModuleAsync();
        await module.ExecuteAsync("DROP TABLE audit.audit_entries");
        var target = Guid.NewGuid();

        await module.Log.RecordAsync(new AuditRecord(At, AuditPrincipal.User(Guid.NewGuid()), "identity.password.changed",
            AuditOutcome.Succeeded, null, target, new Dictionary<string, string>(), "203.0.113.7"), CancellationToken.None);

        var error = Assert.Single(module.Logs.Entries, e => e.Message.StartsWith("Audit entry lost"));
        Assert.Equal("identity.password.changed", error.State["Action"]);
        Assert.Equal("Succeeded", error.State["Outcome"]?.ToString());
        Assert.Contains("identity.password.changed", error.Message);
        Assert.NotNull(error.Exception);
    }

    [Fact]
    public async Task An_unreachable_database_does_not_propagate_either()
    {
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddAuditModule(o => o.ConnectionString = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=secret-value;Timeout=2;Command Timeout=2");
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<IAuditLog>().RecordAsync(new AuditRecord(At, AuditPrincipal.System, "identity.user.locked",
            AuditOutcome.Succeeded, null, null, new Dictionary<string, string>(), null), CancellationToken.None);

        var error = Assert.Single(logs.Entries, e => e.Message.StartsWith("Audit entry lost"));
        Assert.Equal("identity.user.locked", error.State["Action"]);
        Assert.DoesNotContain("secret-value", error.Message);
    }

    [Fact]
    public async Task Migration_creates_the_table_with_jsonb_details_and_its_own_history()
    {
        await using var module = await fixture.CreateModuleAsync();

        Assert.Equal(3, (await module.QueryAsync("SELECT \"MigrationId\" FROM audit.__ef_migrations_history")).Count); // Initial + ExtendAuditEntries (0089) + AuditApprovalIdIndex (0267)
        Assert.Single(await module.QueryAsync(
            "SELECT 1 FROM information_schema.columns WHERE table_schema = 'audit' AND table_name = 'audit_entries' AND column_name = 'Details' AND data_type = 'jsonb'"));
    }

    [Fact]
    public async Task Host_applies_the_audit_migrations_at_startup()
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
        });

        _ = factory.CreateClient();

        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLog>().RecordAsync(new AuditRecord(At, AuditPrincipal.System,
            "identity.recovery.used", AuditOutcome.Succeeded, null, null, new Dictionary<string, string>(), null), CancellationToken.None);
        await using var db = new AuditTestModule(new ServiceCollection().BuildServiceProvider(), connectionString, new CapturingLoggerProvider());
        Assert.Single(await db.QueryAsync("SELECT 1 FROM audit.audit_entries WHERE \"Action\" = 'identity.recovery.used'"));
    }
}
