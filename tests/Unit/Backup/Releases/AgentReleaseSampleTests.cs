using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Releases;

/// <summary>Issue 0221: the JSON sample of the catalogue with an APK, shared with the Kotlin client (issue 0225).</summary>
public sealed class AgentReleaseSampleTests
{
    [Fact]
    public void The_catalogue_with_an_apk_matches_the_shared_sample()
    {
        var hash = "sha256:" + new string('a', 64);
        static string Url(string name) => "/api/agent-releases/packages/" + name;
        var catalog = new AgentReleaseCatalog("1.1.0", new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), new(1, 1),
            [
                new("devicecloud-agent-pc", "windows", "x64", "msi", "devicecloud-agent-1.1.0-win-x64.msi", 5000, hash,
                    Url("devicecloud-agent-1.1.0-win-x64.msi"), Url("devicecloud-agent-1.1.0-win-x64.msi.minisig")),
                new("devicecloud-android", "android", "universal", "apk", "devicecloud-android-1.1.0.apk", 4000, hash,
                    Url("devicecloud-android-1.1.0.apk"), Url("devicecloud-android-1.1.0.apk.minisig"), 10100, 29, "AB:CD:EF:01"),
            ], "RWQtest-public-key");

        var expected = JsonNode.Parse(File.ReadAllText(SamplePath()));
        var actual = JsonSerializer.SerializeToNode(catalog, ProtocolJson.Options);

        Assert.True(JsonNode.DeepEquals(expected, actual), $"Regenerate the sample: {actual!.ToJsonString()}");
    }

    private static string SamplePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "tests", "Fixtures", "protocol-v1", "agent-release-catalog.json");
    }
}
