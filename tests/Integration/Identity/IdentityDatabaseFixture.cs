using System.Security.Cryptography;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>One PostgreSQL container for the Identity persistence tests; every test gets its own migrated database.</summary>
public sealed class IdentityDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new Npgsql.NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    /// <summary>Creates an empty database, registers the module on it and applies the migrations.</summary>
    public async Task<IdentityTestDatabase> CreateAsync(FakeClock? clock = null)
    {
        var name = $"identity_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);

        var services = new ServiceCollection();
        var fake = clock ?? new FakeClock();
        services.AddSingleton<TimeProvider>(fake);
        services.AddIdentityModule(o => o.ConnectionString = ConnectionStringFor(name));
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IdentityMigrator>().MigrateAsync(CancellationToken.None);
        return new IdentityTestDatabase(provider, fake, ConnectionStringFor(name));
    }
}

public sealed class IdentityTestDatabase(ServiceProvider provider, FakeClock clock, string connectionString) : IAsyncDisposable
{
    public FakeClock Clock { get; } = clock;
    public string ConnectionString { get; } = connectionString;

    /// <summary>A new DI scope: its own DbContext, as one request would have.</summary>
    public AsyncServiceScope Scope() => provider.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        Npgsql.NpgsqlConnection.ClearPool(connection); // each test has its own database: do not leave its idle connections to the container limit
    }
}

public sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal static class Samples
{
    public const string Phc = "$argon2id$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA";

    public static User NewUser(string name, DateTimeOffset now, GlobalRole role = GlobalRole.User) =>
        User.Create(UserId.New(), UserName.Create(name), $"Display {name}", role, null, now);

    public static UserCredential NewCredential(User user, DateTimeOffset now) =>
        UserCredential.CreatePassword(UserCredentialId.New(), user.Id, Phc, now);

    public static SecretHash NewHash() => SecretHash.FromBytes(RandomNumberGenerator.GetBytes(SecretHash.ByteLength));

    public static TokenPrefix NewPrefix() => TokenPrefix.Create(Guid.NewGuid().ToString("N")[..TokenPrefix.Length]);
}
