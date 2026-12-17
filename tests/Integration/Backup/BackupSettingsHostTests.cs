using DeviceCloud.Backup.Application.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0106: the Host reads, defaults and validates the Backup settings at startup. It needs no database.</summary>
public sealed class BackupSettingsHostTests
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
    public async Task Without_a_Backup_section_the_documented_defaults_apply()
    {
        await using var factory = Host(new Dictionary<string, string?>());
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IBackupSettings>().Current;

        Assert.Equal(1000, s.ManifestBatchMaxEntries);
        Assert.Equal(TimeSpan.FromDays(7), s.MaxRunDuration);
        Assert.Equal(1000, s.RunIssueListMax);
    }

    [Fact]
    public async Task Values_from_configuration_override_the_defaults()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Backup:ManifestBatchMaxEntries"] = "250", ["Backup:Maintenance:PurgeRunEntriesInterval"] = "00:30:00" });
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IBackupSettings>().Current;

        Assert.Equal(250, s.ManifestBatchMaxEntries);
        Assert.Equal(TimeSpan.FromMinutes(30), s.Maintenance.PurgeRunEntries);
    }

    // Escenario: Backup:ManifestBatchMaxEntries = 0 -> el Host no arranca y el error nombra el ajuste
    [Fact]
    public async Task A_value_out_of_range_stops_the_host_naming_the_setting()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Backup:ManifestBatchMaxEntries"] = "0" });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains("Backup:ManifestBatchMaxEntries", string.Join(" | ", Chain(error).Select(e => e.Message)));
    }
}
