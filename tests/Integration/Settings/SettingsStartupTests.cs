using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using HostFailureLog = DeviceCloud.Integration.Tests.Identity.CapturingLoggerProvider;

namespace DeviceCloud.Integration.Tests.Settings;

/// <summary>Issue 0136: migration, repository and seeding when the Host starts, against PostgreSQL.</summary>
public sealed class SettingsStartupTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private readonly string _database = $"settings_{Guid.NewGuid():N}";
    private OidcTestHost? _host;

    private string ConnectionString => fixture.ConnectionStringFor(_database);

    public async Task InitializeAsync()
    {
        // The Data Protection ring check runs before every hosted service and needs the database to exist.
        await using var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {_database}", admin);
        await create.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
            await _host.DisposeAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task<(OidcTestHost Host, CapturingLoggerProvider Logs)> StartAsync(params (string Key, string Value)[] configuration)
    {
        if (_host is not null)
            await _host.DisposeAsync();
        _host = null;
        var logs = new CapturingLoggerProvider();
        _host = await OidcTestHost.StartAsync(ConnectionString, harness: false, logProvider: logs,
            settings: configuration.ToDictionary(c => c.Key, c => c.Value), configureServices: AddTestSettings);
        return (_host, logs);
    }

    private static void AddTestSettings(IServiceCollection services)
    {
        services.AddSingleton<ISettingCatalogContribution, TestSettings>();
        services.AddSingleton<ISettingRuleContribution, TestPatchNotAboveFile>();
    }

    private static string Reader(OidcTestHost host, string key) => host.Factory.Services.GetRequiredService<ISettingsReader>().Current.GetJson(key);

    private async Task<SettingRow> RowAsync(string key)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"ValueJson\"::text, \"Source\", \"Version\" FROM settings.\"Setting\" WHERE \"Key\" = @key", connection);
        command.Parameters.AddWithValue("key", key);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"no row for {key}");
        return new SettingRow(reader.GetString(0), reader.GetString(1), reader.GetInt32(2));
    }

    private sealed record SettingRow(string Value, string Source, int Version);

    private async Task EditAsync(string key, string json)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE settings.\"Setting\" SET \"ValueJson\" = @value::jsonb, \"Source\" = 'Edited', \"Version\" = \"Version\" + 1 WHERE \"Key\" = @key", connection);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("value", json);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static void AssertLogged(CapturingLoggerProvider logs, params string[] fragments)
    {
        lock (logs.Lines)
            Assert.Contains(logs.Lines, l => fragments.All(f => l.Contains(f, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_first_start_seeds_from_the_configuration_and_the_next_ones_follow_it_until_edited()
    {
        var (host, _) = await StartAsync(("Test:Limit", "20"));
        Assert.Equal(new SettingRow("20", "Environment", 1), await RowAsync("Test:Limit"));
        Assert.Equal("20", Reader(host, "Test:Limit"));
        Assert.Equal(new SettingRow("100", "Default", 1), await RowAsync("Test:File"));

        (host, _) = await StartAsync(("Test:Limit", "30"));
        Assert.Equal(new SettingRow("30", "Environment", 2), await RowAsync("Test:Limit"));
        Assert.Equal("30", Reader(host, "Test:Limit"));

        await EditAsync("Test:Limit", "50");
        (host, var logs) = await StartAsync(("Test:Limit", "30"));
        Assert.Equal(new SettingRow("50", "Edited", 3), await RowAsync("Test:Limit"));
        Assert.Equal("50", Reader(host, "Test:Limit"));
        AssertLogged(logs, "Test:Limit", "50", "30");

        (host, logs) = await StartAsync(("Test:Limit", "500"));
        Assert.Equal("50", Reader(host, "Test:Limit"));
        AssertLogged(logs, "Test:Limit", "500", "1..100");

        await EditAsync("Test:Limit", "150");
        (host, logs) = await StartAsync();
        Assert.Equal("10", Reader(host, "Test:Limit"));
        AssertLogged(logs, "Test:Limit", "150");
    }

    // WebApplicationFactory hides the exception of a failed start (Program catches it and exits), so the message is read from the
    // "Hosting failed to start" log, which carries the exception.
    private async Task<string> FailedStartLogAsync(params (string Key, string Value)[] configuration)
    {
        using var logs = new HostFailureLog();
        await Assert.ThrowsAnyAsync<Exception>(() => OidcTestHost.StartAsync(ConnectionString, harness: false, logProvider: logs,
            settings: configuration.ToDictionary(c => c.Key, c => c.Value), configureServices: AddTestSettings));
        return string.Join("\n", logs.Messages);
    }

    [Fact]
    public async Task An_out_of_range_configured_value_stops_the_host_naming_key_and_range()
    {
        var log = await FailedStartLogAsync(("Test:Limit", "500"));

        Assert.Contains("SettingsStartupException", log);
        Assert.Contains("Test:Limit", log);
        Assert.Contains("1..100", log);
    }

    [Fact]
    public async Task A_broken_rule_of_the_configuration_stops_the_host_naming_rule_and_keys()
    {
        var log = await FailedStartLogAsync(("Test:Patch", "200"));

        Assert.Contains("SettingsStartupException", log);
        Assert.Contains("Test:PatchNotAboveFile", log);
        Assert.Contains("Test:Patch", log);
        Assert.Contains("Test:File", log);
    }

    [Fact]
    public async Task The_repository_inserts_only_missing_keys_and_updates_only_the_expected_version()
    {
        var (host, _) = await StartAsync();
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISettingRepository>();
        var user = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var record = new SettingRecord("Test:Other", "{\"a\":1}", SettingSource.Edited, null, at, user, 1);

        Assert.True(await repository.InsertIfMissingAsync(record, default));
        Assert.False(await repository.InsertIfMissingAsync(record with { ValueJson = "2" }, default));
        Assert.False(await repository.UpdateIfVersionAsync(record with { ValueJson = "3", Version = 3 }, 2, default));
        Assert.True(await repository.UpdateIfVersionAsync(record with { ValueJson = "4", SeededValueJson = "5", Version = 2 }, 1, default));

        var stored = (await repository.GetAsync("Test:Other", default))!;
        Assert.Equal(record with { ValueJson = "4", SeededValueJson = "5", Version = 2 }, stored);
        Assert.Contains(stored, await repository.ListAsync(default));
        Assert.Null(await repository.GetAsync("Test:Missing", default));
    }
}
