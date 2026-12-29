using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0270: settings, migrations and persistence when the Host starts.</summary>
public sealed class ApprovalsStartupTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private readonly string _database = $"approvals_{Guid.NewGuid():N}";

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
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private Task<OidcTestHost> StartAsync(Identity.CapturingLoggerProvider? logs = null, params (string Key, string Value)[] configuration) =>
        OidcTestHost.StartAsync(ConnectionString, harness: false, logProvider: logs,
            settings: configuration.ToDictionary(c => c.Key, c => c.Value));

    private static async Task<bool> ConsumeAsync(OidcTestHost host, Guid jti)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IConfirmationNonceStore>()
            .TryConsumeAsync(jti, Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(5), CancellationToken.None);
    }

    [Fact]
    public async Task A_nonce_stays_consumed_after_the_Host_restarts()
    {
        var jti = Guid.NewGuid();
        await using (var host = await StartAsync())
        {
            Assert.True(await ConsumeAsync(host, jti));
            Assert.False(await ConsumeAsync(host, jti));
        }

        await using var restarted = await StartAsync();
        Assert.False(await ConsumeAsync(restarted, jti));
    }

    [Fact]
    public async Task The_Host_starts_with_the_configured_settings()
    {
        await using var host = await StartAsync(configuration: [("Approvals:Lifetime", "02:00:00"), ("Approvals:ExecutionTimeout", "00:05:00")]);

        var settings = host.Factory.Services.GetRequiredService<IApprovalsSettings>().Current;

        Assert.Equal(TimeSpan.FromHours(2), settings.Lifetime);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.ExecutionTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.Maintenance.Interval);
    }

    [Theory]
    [InlineData("Approvals:ExecutionTimeout", "00:08:00", "Approvals:ExecutingStaleAfter")]
    [InlineData("Approvals:Lifetime", "2.00:00:00", "Approvals:Lifetime")]
    public async Task The_Host_does_not_start_with_an_invalid_setting(string key, string value, string named)
    {
        using var logs = new Identity.CapturingLoggerProvider();

        var failure = await Record.ExceptionAsync(async () => await (await StartAsync(logs, (key, value))).DisposeAsync());

        Assert.NotNull(failure);
        var output = string.Join('\n', logs.Messages) + failure;
        Assert.Contains(key, output);
        Assert.Contains(named, output);
    }
}
