using DeviceCloud.Ingest.Application.Ports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest;

/// <summary>Issue 0107: the Host reads, defaults and validates the Ingest settings at startup. It needs no database.</summary>
public sealed class IngestSettingsHostTests
{
    private static WebApplicationFactory<Program> Host(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    [Fact]
    public async Task Without_an_Ingest_section_the_documented_defaults_apply()
    {
        await using var factory = Host(new Dictionary<string, string?>());
        using var client = factory.CreateClient();

        var s = factory.Services.GetService<IIngestSettings>()?.Current;

        Assert.NotNull(s);
        Assert.Equal(64L * 1024 * 1024, s.MaxPatchBytes);
        Assert.Equal(8, s.MaxOpenUploadsPerDevice);
        Assert.Equal("/data/staging", s.StagingRootPath);
    }

    [Fact]
    public async Task Values_from_configuration_override_the_defaults()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Ingest:MaxOpenUploadsPerDevice"] = "12", ["Ingest:Staging:RootPath"] = "/srv/staging", ["Ingest:Maintenance:CleanStagingInterval"] = "00:30:00" });
        using var client = factory.CreateClient();

        var s = factory.Services.GetService<IIngestSettings>()?.Current;

        Assert.NotNull(s);
        Assert.Equal(12, s.MaxOpenUploadsPerDevice);
        Assert.Equal("/srv/staging", s.StagingRootPath);
        Assert.Equal(TimeSpan.FromMinutes(30), s.Maintenance.CleanStaging);
    }

    // Escenario: Ingest:MaxPatchBytes = 0 -> el Host no arranca y el error nombra el ajuste
    [Fact]
    public async Task A_value_out_of_range_stops_the_host_naming_the_setting()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Ingest:MaxPatchBytes"] = "0" });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains("Ingest:MaxPatchBytes", string.Join(" | ", Chain(error).Select(e => e.Message)));
    }
}
