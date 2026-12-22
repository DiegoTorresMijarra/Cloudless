using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Storage.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using HostFailureLog = DeviceCloud.Integration.Tests.Identity.CapturingLoggerProvider;
using HostLog = DeviceCloud.Integration.Tests.CapturingLoggerProvider;

namespace DeviceCloud.Integration.Tests.Settings;

/// <summary>Issue 0138: business keys do not go through the options binder, so a text it cannot convert is judged by Settings (settings.md 7.1).</summary>
public sealed class UnconvertibleSettingsHostTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private readonly string _database = $"settings_unconvertible_{Guid.NewGuid():N}";
    private OidcTestHost? _host;

    private string ConnectionString => fixture.ConnectionStringFor(_database);

    public async Task InitializeAsync()
    {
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

    private async Task<(OidcTestHost Host, HostLog Logs)> StartAsync(params (string Key, string Value)[] configuration)
    {
        if (_host is not null)
            await _host.DisposeAsync();
        _host = null;
        var logs = new HostLog();
        _host = await OidcTestHost.StartAsync(ConnectionString, harness: false, logProvider: logs,
            settings: configuration.ToDictionary(c => c.Key, c => c.Value));
        return (_host, logs);
    }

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

    private static string Reader(OidcTestHost host, string key) => host.Factory.Services.GetRequiredService<ISettingsReader>().Current.GetJson(key);

    [Theory]
    [InlineData("Storage:DefaultTrashDays", "7", "abc")]
    [InlineData("Storage:Zip:MaxFiles", "500", "many")]
    [InlineData("Storage:DefaultVersioning", "{\"Enabled\":false,\"MaxVersions\":3,\"MaxAgeDays\":null}", "perhaps", "Storage:DefaultVersioning:Enabled")]
    [InlineData("Ingest:MaxFileBytes", "209715200", "10GB")]
    [InlineData("Backup:MassDeletionMaxFiles", "50", "abc")]
    [InlineData("Identity:LockoutDuration", "\"PT30M\"", "soon")]
    public async Task An_edited_setting_with_an_unconvertible_configured_value_starts_with_a_warning(
        string key, string edited, string configured, string? configurationKey = null)
    {
        var (host, _) = await StartAsync();
        await EditAsync(key, edited);
        var stored = edited;

        (host, var logs) = await StartAsync((configurationKey ?? key, configured));

        Assert.Equal(System.Text.Json.Nodes.JsonNode.Parse(stored)!.ToJsonString(), System.Text.Json.Nodes.JsonNode.Parse(Reader(host, key))!.ToJsonString());
        lock (logs.Lines)
            Assert.Contains(logs.Lines, l => l.Contains(key, StringComparison.Ordinal) && l.Contains(configured, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Storage:DefaultTrashDays", "abc")]
    [InlineData("Ingest:MaxFileBytes", "10GB")]
    [InlineData("Backup:MassDeletionMaxFiles", "abc")]
    [InlineData("Identity:LockoutDuration", "soon")]
    public async Task An_unconvertible_value_of_an_unedited_setting_stops_the_host_naming_the_key(string key, string configured)
    {
        using var logs = new HostFailureLog();

        await Assert.ThrowsAnyAsync<Exception>(() => OidcTestHost.StartAsync(ConnectionString, harness: false, logProvider: logs,
            settings: new Dictionary<string, string> { [key] = configured }));

        var log = string.Join("\n", logs.Messages);
        Assert.Contains("SettingsStartupException", log);
        Assert.Contains($"Setting {key}:", log);
    }

    [Fact]
    public async Task An_iso_8601_duration_seeds_the_setting()
    {
        var (host, _) = await StartAsync(("Identity:LockoutDuration", "PT17M"));

        Assert.Equal("\"PT17M\"", Reader(host, "Identity:LockoutDuration"));
        Assert.Equal(TimeSpan.FromMinutes(17), host.Factory.Services.GetRequiredService<IIdentitySettings>().Current.LockoutDuration);
    }

    [Fact]
    public async Task The_infrastructure_keys_are_still_bound()
    {
        var (host, _) = await StartAsync(("Storage:DefaultTrashDays", "7"), ("Storage:Zip:MaxFiles", "500"));

        Assert.Equal(500, host.Factory.Services.GetRequiredService<IStorageSettings>().Current.Zip.MaxFiles);
        Assert.Equal(7, host.Factory.Services.GetRequiredService<IStorageSettings>().Current.DefaultTrashDays);
    }
}
