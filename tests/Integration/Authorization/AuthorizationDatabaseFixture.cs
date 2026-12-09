using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>One PostgreSQL container for the Authorization persistence tests; every test gets its own migrated database.</summary>
public sealed class AuthorizationDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public async Task<AuthorizationTestDatabase> CreateAsync(AuthorizationSettingsSnapshot? settings = null, bool migrate = true)
    {
        var name = $"authz_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);

        var services = new ServiceCollection();
        services.AddSingleton<IAuthorizationSettings>(new FixedSettings(settings ?? new AuthorizationSettingsSnapshot
        {
            TransactionRetry = new TransactionRetrySettings(3, TimeSpan.FromMilliseconds(10)),
        }));
        services.AddAuthorizationPersistence(o => o.ConnectionString = ConnectionStringFor(name));
        var provider = services.BuildServiceProvider();
        if (migrate) await provider.GetRequiredService<AuthorizationMigrator>().MigrateAsync(CancellationToken.None);
        return new AuthorizationTestDatabase(provider, ConnectionStringFor(name));
    }
}

public sealed class AuthorizationTestDatabase(ServiceProvider provider, string connectionString) : IAsyncDisposable
{
    public string ConnectionString { get; } = connectionString;
    public ServiceProvider Provider { get; } = provider;

    /// <summary>A new DI scope: its own DbContext and repositories, as one request would have.</summary>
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
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T));
    }

    public async Task<int> ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }
}

internal sealed class FixedSettings(AuthorizationSettingsSnapshot snapshot) : IAuthorizationSettings
{
    public AuthorizationSettingsSnapshot Current { get; } = snapshot;
}
