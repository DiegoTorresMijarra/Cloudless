using System.Globalization;
using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>Issue 0098: retention of the audit on PostgreSQL (batch delete by LastAt, the job's use case) and the settings check at startup.</summary>
public sealed class PurgeExpiredAuditTests(AuditDatabaseFixture fixture) : IClassFixture<AuditDatabaseFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<(AuditTestModule Module, ServiceProvider Provider)> CreateAsync(int retentionDays = 30)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddSingleton<TimeProvider>(new FixedClock(Now));
        services.AddAuditModule(o => o.ConnectionString = connectionString);
        services.Configure<AuditAggregationOptions>(o => o.RetentionDays = retentionDays);
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<AuditMigrator>().MigrateAsync(CancellationToken.None);
        return (new AuditTestModule(provider, connectionString, logs), provider);
    }

    private static string Ts(DateTimeOffset value) => "'" + value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) + "'::timestamptz";

    private static Task InsertAsync(AuditTestModule module, string action, DateTimeOffset at, DateTimeOffset lastAt, int count = 1) => module.ExecuteAsync(
        "INSERT INTO audit.audit_entries (\"Id\", \"At\", \"PrincipalType\", \"Action\", \"Details\", \"Outcome\", \"RepeatCount\", \"LastAt\") " +
        $"SELECT gen_random_uuid(), {Ts(at)}, 'System', '{action}', '{{}}'::jsonb, 'Succeeded', 1, {Ts(lastAt)} FROM generate_series(1, {count})");

    private static async Task<List<string>> ActionsAsync(AuditTestModule module) =>
        (await module.QueryAsync("SELECT \"Action\" FROM audit.audit_entries ORDER BY \"Action\"")).Select(r => (string)r["Action"]!).ToList();

    // Escenario: la retención borra lo antiguo
    [Fact]
    public async Task The_pass_deletes_entries_older_than_the_retention_and_records_the_count()
    {
        var (module, provider) = await CreateAsync(30);
        await using var _m = module;
        await InsertAsync(module, "old.entry", Now.AddDays(-40), Now.AddDays(-40));
        await InsertAsync(module, "recent.entry", Now.AddDays(-10), Now.AddDays(-10));

        await using var scope = provider.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<PurgeExpiredAudit>().RunAsync(CancellationToken.None);

        Assert.Equal(1, deleted);
        Assert.Equal(["audit.retention.applied", "recent.entry"], await ActionsAsync(module));
        var applied = Assert.Single(await module.QueryAsync(
            "SELECT \"PrincipalType\", \"Outcome\", \"Details\"->'data'->>'deleted' AS deleted FROM audit.audit_entries WHERE \"Action\" = 'audit.retention.applied'"));
        Assert.Equal("1", applied["deleted"]);
        Assert.Equal("System", applied["PrincipalType"]);
        Assert.Equal("Succeeded", applied["Outcome"]);
    }

    // Escenario: una entrada agregada reciente se conserva
    [Fact]
    public async Task An_aggregated_entry_with_a_recent_last_instant_is_kept()
    {
        var (module, provider) = await CreateAsync(30);
        await using var _m = module;
        await InsertAsync(module, "aggregated.recent", Now.AddDays(-40), Now.AddDays(-1));
        await InsertAsync(module, "aggregated.expired", Now.AddDays(-45), Now.AddDays(-35));

        await using var scope = provider.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<PurgeExpiredAudit>().RunAsync(CancellationToken.None);

        Assert.Equal(1, deleted);
        Assert.Equal(["aggregated.recent", "audit.retention.applied"], await ActionsAsync(module));
    }

    [Fact]
    public async Task The_batch_delete_goes_past_one_batch_and_leaves_the_rest()
    {
        var (module, provider) = await CreateAsync(30);
        await using var _m = module;
        await InsertAsync(module, "old.entry", Now.AddDays(-90), Now.AddDays(-90), 2500);
        await InsertAsync(module, "recent.entry", Now.AddDays(-2), Now.AddDays(-2), 7);

        await using var scope = provider.CreateAsyncScope();
        var purge = new PurgeExpiredAudit(provider.GetRequiredService<IAuditMaintenance>(), provider.GetRequiredService<IAuditLog>(),
            provider.GetRequiredService<AuditRetentionSettings>(), new FixedClock(Now)) { BatchSize = 1000 };
        var deleted = await purge.RunAsync(CancellationToken.None);

        Assert.Equal(2500, deleted);
        var rows = await module.QueryAsync("SELECT count(*) AS n FROM audit.audit_entries WHERE \"Action\" = 'old.entry'");
        Assert.Equal(0L, rows[0]["n"]);
        rows = await module.QueryAsync("SELECT count(*) AS n FROM audit.audit_entries WHERE \"Action\" = 'recent.entry'");
        Assert.Equal(7L, rows[0]["n"]);
    }

    [Fact]
    public async Task A_batch_deletes_at_most_the_batch_size()
    {
        var (module, provider) = await CreateAsync(30);
        await using var _m = module;
        await InsertAsync(module, "old.entry", Now.AddDays(-90), Now.AddDays(-90), 50);

        var deleted = await provider.GetRequiredService<IAuditMaintenance>().DeleteExpiredBatchAsync(Now.AddDays(-30), 20, CancellationToken.None);

        Assert.Equal(20, deleted);
        Assert.Equal(30L, (await module.QueryAsync("SELECT count(*) AS n FROM audit.audit_entries"))[0]["n"]);
    }

    [Fact]
    public async Task One_million_entries_are_purged_in_batches()
    {
        var (module, provider) = await CreateAsync(30);
        await using var _m = module;
        await InsertAsync(module, "old.entry", Now.AddDays(-90), Now.AddDays(-90), 900_000);
        await InsertAsync(module, "recent.entry", Now.AddDays(-2), Now.AddDays(-2), 100_000);

        await using var scope = provider.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<PurgeExpiredAudit>().RunAsync(CancellationToken.None);

        Assert.Equal(900_000, deleted);
        Assert.Equal(100_001L, (await module.QueryAsync("SELECT count(*) AS n FROM audit.audit_entries"))[0]["n"]);
    }

    // Escenario: ajuste no válido, el Host no arranca
    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    [Theory]
    [InlineData("Audit:RetentionDays", "5")]
    [InlineData("Audit:RetentionDays", "3651")]
    [InlineData("Audit:Maintenance:RetentionInterval", "00:10:00")]
    [InlineData("Audit:Maintenance:RetentionInterval", "8.00:00:00")]
    public async Task An_invalid_retention_setting_stops_the_host_naming_the_setting(string key, string value)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting(key, value));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains(Chain(error), e => e.Message.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Valid_retention_settings_start_the_host()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Audit:RetentionDays", "30");
            b.UseSetting("Audit:Maintenance:RetentionInterval", "01:00:00");
        });

        using var client = factory.CreateClient();
        Assert.Equal(30, factory.Services.GetRequiredService<IOptions<AuditAggregationOptions>>().Value.RetentionDays);
    }
}
