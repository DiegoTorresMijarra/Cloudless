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

    // Escenario: arranque sin base de datos
    [Fact]
    public async Task Host_fails_to_start_with_a_connection_message_when_postgres_is_unreachable()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DeviceCloud", Unreachable);
                b.UseDataProtectionCertificate();
                b.UseSetting("Identity:PublicUrls:0", PublicUrl);
            });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        var message = string.Join(" | ", Chain(error).Select(e => e.Message));
        Assert.Contains("cannot connect to PostgreSQL", message);
        Assert.Contains("127.0.0.1:1", message);
        Assert.DoesNotContain("secret-value", message); // never echo the password
    }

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
    public async Task Host_does_not_touch_the_database_when_automatic_migrations_are_disabled()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", Unreachable);
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", PublicUrl);
        });

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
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
