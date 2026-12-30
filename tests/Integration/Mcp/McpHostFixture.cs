using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>A Host over its own database, for one test.</summary>
internal sealed class McpHost : IAsyncDisposable
{
    private readonly string _connectionString;

    private McpHost(OidcTestHost host, string connectionString) => (Host, _connectionString) = (host, connectionString);

    public OidcTestHost Host { get; }

    public static async Task<McpHost> StartAsync(IdentityDatabaseFixture fixture, bool harness = true,
        Dictionary<string, string>? settings = null, bool kestrel = false,
        Action<IServiceCollection>? configure = null)
    {
        var database = $"mcp_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var values = settings ?? [];
        values["Identity:RateLimitPerMinute"] = "1000";
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: values,
            configureServices: services =>
            {
                if (harness) McpTestHarness.Add(services);
                configure?.Invoke(services);
            }, kestrel: kestrel);
        return new McpHost(host, connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
    }
}
