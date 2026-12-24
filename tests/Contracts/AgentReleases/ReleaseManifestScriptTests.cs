using System.Diagnostics;
using DeviceCloud.Api.Backup;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Infrastructure.Releases;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Contract.Tests;

/// <summary>Issue 0209: the manifest that the release generates is read by the catalogue of the server, the real reader.</summary>
public sealed class ReleaseManifestScriptTests
{
    [LinuxFact]
    public async Task The_server_catalogue_lists_the_three_packages_of_a_generated_manifest()
    {
        var directory = Directory.CreateTempSubdirectory("release-manifest-").FullName;
        try
        {
            string[] names = ["devicecloud-agent-1.5.0-x64.msi", "devicecloud-agent_1.5.0_amd64.deb", "devicecloud-agent-1.5.0-linux-x64.tar.gz"];
            foreach (var name in names)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, name), "content of " + name);
                await File.WriteAllTextAsync(Path.Combine(directory, name + ".minisig"), "signature of " + name);
            }
            await RunAsync("manifest", "--version", "1.5.0", "--dir", directory, "--published-at", "2026-12-01T10:00:00Z");

            var catalog = new FileSystemAgentReleaseCatalog(Options.Create(new AgentReleaseOptions { PackagesPath = directory }),
                NullLogger<FileSystemAgentReleaseCatalog>.Instance);
            var snapshot = await catalog.GetAsync(default);

            Assert.Empty(snapshot.Exclusions);
            Assert.Equal("1.5.0", snapshot.Version);
            Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), snapshot.PublishedAt);
            Assert.Equal(new AgentReleaseProtocolInfo(ProtocolVersions.Current, ProtocolVersions.Minimum), snapshot.Protocol);
            Assert.Equal([("windows", "msi", names[0]), ("linux", "deb", names[1]), ("linux", "tar.gz", names[2])],
                snapshot.Packages.Select(p => (p.Os, p.Kind, p.FileName)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task RunAsync(params string[] arguments)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "DeviceCloud.slnx"))) root = root.Parent!;
        var start = new ProcessStartInfo("bash") { RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(root.FullName, "scripts", "agent-release.sh"));
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }
}

/// <summary>Skipped, visibly, outside Linux: the release scripts need bash and GNU coreutils.</summary>
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "The release scripts run on Linux only.";
    }
}
