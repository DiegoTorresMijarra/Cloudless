using DeviceCloud.Identity.Infrastructure;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0017: the Host applies the Identity migrations at startup and fails clearly without a database.</summary>
public sealed class IdentityStartupTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string PublicUrl = "https://nube.example.org";
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=devicecloud;Username=x;Password=secret-value;Timeout=3;Command Timeout=3";

    // Escenario: arranque sin base de datos. The Host as a process, with and without automatic migrations: see
    // KeyRingStartupTests.An_unreachable_database_stops_the_host_with_key_ring_unreachable (the ring check runs first and
    // Program turns its exception into exit code 1, which an in-process host cannot observe).

    [Fact]
    public async Task Migrator_reports_the_connection_problem()
    {
        var services = new ServiceCollection();
        services.AddIdentityModule(o => o.ConnectionString = Unreachable);
        await using var provider = services.BuildServiceProvider();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.GetRequiredService<IdentityMigrator>().MigrateAsync(CancellationToken.None));

        Assert.Contains("cannot connect to PostgreSQL", error.Message);
    }

    [Fact]
    public async Task Host_applies_the_migrations_at_startup()
    {
        var database = $"host_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor(database));
                b.UseTemporaryBlobRoot();
                b.UseDataProtectionCertificate();
                b.UseSetting("Identity:PublicUrls:0", PublicUrl);
            });
        using var client = factory.CreateClient();

        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await context.Users.CountAsync());
    }

    [Fact]
    public async Task With_automatic_migrations_disabled_the_host_starts_without_migrating()
    {
        var database = $"nomigrate_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor(database));
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", PublicUrl);
        });

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        await using var connection = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor(database));
        await connection.OpenAsync();
        await using var count = new Npgsql.NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'identity'", connection);
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
    }

    private static IEnumerable<Exception> Chain(Exception e)
    {
        for (var current = e; current is not null; current = current.InnerException!)
        {
            yield return current;
            if (current.InnerException is null) yield break;
        }
    }
}
