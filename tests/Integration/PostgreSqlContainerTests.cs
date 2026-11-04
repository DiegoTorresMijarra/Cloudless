using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>Proves that Testcontainers can start PostgreSQL in this environment (local, cloud session or CI with DinD).</summary>
public class PostgreSqlContainerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async Task InitializeAsync() => await _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    [Fact]
    public async Task Container_accepts_queries()
    {
        var result = await _postgres.ExecScriptAsync("SELECT 1;");

        Assert.Equal(0, result.ExitCode);
    }
}
