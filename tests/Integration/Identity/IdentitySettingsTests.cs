using DeviceCloud.Identity.Application.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0019: the Host reads, defaults and validates the Identity settings at startup.</summary>
public sealed class IdentitySettingsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{

    private WebApplicationFactory<Program> Host(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor("postgres")); // reachable: the ring check always runs
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    private async Task<string> StartupFailure(IDictionary<string, string?> settings)
    {
        await using var factory = Host(settings);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));
        return string.Join(" | ", Chain(error).Select(e => e.Message));
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    // Escenario: valores por defecto
    [Fact]
    public async Task Only_the_public_url_is_needed_and_the_documented_defaults_apply()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Identity:PublicUrls:0"] = "https://nube.example.org/" });
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IIdentitySettings>().Current;

        Assert.Equal(TimeSpan.FromMinutes(15), s.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(30), s.PwaRefreshLifetime);
        Assert.Equal(TimeSpan.FromDays(180), s.DeviceRefreshLifetime);
        Assert.Equal(TimeSpan.Zero, s.RefreshReuseLeeway);
        Assert.Equal(TimeSpan.FromSeconds(10), s.DeviceRefreshReuseLeeway);
        Assert.Equal(TimeSpan.FromMinutes(15), s.LockoutDuration);
        Assert.Equal(TimeSpan.FromMinutes(10), s.DeviceLinkCodeLifetime);
        Assert.Equal("https://nube.example.org", s.CanonicalPublicUrl);
    }

    [Fact]
    public async Task Values_from_configuration_override_the_defaults()
    {
        await using var factory = Host(new Dictionary<string, string?>
        {
            ["Identity:PublicUrls:0"] = "https://nube.example.org",
            ["Identity:AccessTokenLifetime"] = "00:30:00",
            ["Identity:LockoutScope"] = "AccountAndSourceAddress",
            ["Identity:DeviceRefreshReuseLeeway"] = "00:00:20",
        });
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IIdentitySettings>().Current;

        Assert.Equal(TimeSpan.FromMinutes(30), s.AccessTokenLifetime);
        Assert.Equal(LockoutScope.AccountAndSourceAddress, s.LockoutScope);
        Assert.Equal(TimeSpan.FromSeconds(20), s.DeviceRefreshReuseLeeway);
    }

    // Escenario: valor fuera de rango
    [Fact]
    public async Task A_value_out_of_range_stops_the_host_naming_the_setting_and_the_range()
    {
        var message = await StartupFailure(new Dictionary<string, string?>
        {
            ["Identity:PublicUrls:0"] = "https://nube.example.org",
            ["Identity:AccessTokenLifetime"] = "02:00:00",
        });

        Assert.Contains("Identity:AccessTokenLifetime", message);
        Assert.Contains("00:05:00", message);
        Assert.Contains("01:00:00", message);
    }

    // Escenario: intento de cambiar el umbral de bloqueo
    [Fact]
    public async Task Changing_the_lockout_threshold_stops_the_host()
    {
        var message = await StartupFailure(new Dictionary<string, string?>
        {
            ["Identity:PublicUrls:0"] = "https://nube.example.org",
            ["Identity:LockoutThreshold"] = "10",
        });

        Assert.Contains("Identity:LockoutThreshold", message);
        Assert.Contains("fixed", message);
    }

    // Escenario: URL pública ausente
    [Fact]
    public async Task A_missing_public_url_stops_the_host()
    {
        var message = await StartupFailure(new Dictionary<string, string?>());

        Assert.Contains("Identity:PublicUrls", message);
        Assert.Contains("absolute", message);
    }

    [Fact]
    public async Task A_relative_public_url_stops_the_host()
    {
        var message = await StartupFailure(new Dictionary<string, string?> { ["Identity:PublicUrls:0"] = "nube.local" });

        Assert.Contains("Identity:PublicUrls:0", message);
    }
}
