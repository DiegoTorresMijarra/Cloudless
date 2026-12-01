using DeviceCloud.Storage.Application.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0043: the Host reads, defaults and validates the Storage settings at startup. It needs no database.</summary>
public sealed class StorageSettingsTests
{
    private static WebApplicationFactory<Program> Host(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    private static async Task<string> StartupFailure(IDictionary<string, string?> settings)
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
    public async Task Without_a_Storage_section_the_documented_defaults_apply()
    {
        await using var factory = Host(new Dictionary<string, string?>());
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IStorageSettings>().Current;

        Assert.True(s.DefaultVersioning.Enabled);
        Assert.Equal(10, s.DefaultVersioning.MaxVersions);
        Assert.Equal(90, s.DefaultVersioning.MaxAgeDays);
        Assert.Equal(30, s.DefaultTrashDays);
        Assert.Equal(TimeSpan.FromDays(7), s.BlobGcGracePeriod);
        Assert.Equal(BlobStoreProvider.FileSystem, s.BlobStore.Provider);
        Assert.Equal("/data/blobs", s.BlobStore.FileSystemRootPath);
    }

    [Fact]
    public async Task Values_from_configuration_override_the_defaults()
    {
        await using var factory = Host(new Dictionary<string, string?>
        {
            ["Storage:DefaultTrashDays"] = "45",
            ["Storage:BlobGcGracePeriod"] = "3.00:00:00",
            ["Storage:DefaultVersioning:MaxVersions"] = "25",
            ["Storage:DefaultUserQuotaBytes"] = "1073741824",
            ["Storage:BlobStore:Provider"] = "S3",
            ["Storage:BlobStore:S3:Endpoint"] = "http://seaweed:8333",
            ["Storage:BlobStore:S3:Bucket"] = "device-cloud",
        });
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IStorageSettings>().Current;

        Assert.Equal(45, s.DefaultTrashDays);
        Assert.Equal(TimeSpan.FromDays(3), s.BlobGcGracePeriod);
        Assert.Equal(25, s.DefaultVersioning.MaxVersions);
        Assert.Equal(1073741824, s.DefaultUserQuotaBytes);
        Assert.Equal(BlobStoreProvider.S3, s.BlobStore.Provider);
        Assert.Equal("http://seaweed:8333", s.BlobStore.S3Endpoint);
    }

    // Escenario: valor fuera de rango
    [Fact]
    public async Task A_value_out_of_range_stops_the_host_naming_the_setting_and_the_range()
    {
        var message = await StartupFailure(new Dictionary<string, string?> { ["Storage:BlobGcGracePeriod"] = "0.00:00:00" });

        Assert.Contains("Storage:BlobGcGracePeriod", message);
        Assert.Contains("1.00:00:00", message);
        Assert.Contains("90.00:00:00", message);
    }

    // Escenario: proveedor desconocido
    [Fact]
    public async Task An_unknown_provider_stops_the_host_listing_the_admitted_ones()
    {
        var message = await StartupFailure(new Dictionary<string, string?> { ["Storage:BlobStore:Provider"] = "Ftp" });

        Assert.Contains("Storage:BlobStore:Provider", message);
        Assert.Contains("FileSystem", message);
        Assert.Contains("S3", message);
    }
}
