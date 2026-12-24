using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0215: with a credential that others can read and that cannot be fixed, the agent does not start.</summary>
public sealed partial class BackgroundAgentTests
{
    [RootFact]
    [SupportedOSPlatform("linux")]
    public async Task A_readable_credential_that_cannot_be_fixed_stops_the_agent_before_any_request()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var requests = 0;
        await using var front = await Front.StartAsync(cloud.Host, _ =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(false);
        });
        var deviceId = await LinkedAsync(cloud, front.Url);
        await cloud.AddJobAsync(Guid.Parse(deviceId), "Fotos");
        var credential = Path.Combine(cloud.Device.Paths.Config.Value, "credential.json");
        // The legitimate case: a mode that can be fixed is fixed and the agent works.
        File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var fixable = new Cli(cloud.Device);
        Assert.True(await fixable.RunAsync("run-now", "--wait") == CliExit.Ok, fixable.All);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(credential));
        Assert.True(requests > 0);

        // Another owner: the mode is not the agent's to change.
        File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.Equal(0, Shell.Run("chown", "65534", credential).Code);
        requests = 0;
        foreach (var command in new[] { "run-now", "status" })
        {
            var refused = new Cli(cloud.Device);
            var exit = await refused.RunAsync(command).WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.NotEqual(CliExit.Ok, exit);
            Assert.Contains("insegura", refused.All, StringComparison.Ordinal);
        }

        // The background process itself, which is what the startup of the session runs.
        var context = new Cli(cloud.Device).Context;
        var log = new List<string>();
        var background = new BackgroundAgent(context.Services with { Log = log.Add }, context.Options);
        Assert.Equal(BackgroundExit.Refused, await background.RunAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Contains(log, line => line.Contains("insegura", StringComparison.Ordinal));

        Assert.Equal(0, requests);
    }
}
