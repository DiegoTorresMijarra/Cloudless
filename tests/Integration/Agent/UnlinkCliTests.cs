using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Platform.Linux;
using Microsoft.AspNetCore.Http;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0220: `unlink` (agente-pc.md 7.3).</summary>
public sealed partial class BackgroundAgentTests
{
    private static async Task<string> DeviceStatusAsync(Cloud cloud, string deviceId)
    {
        var response = await SendAsync(cloud.Host, HttpMethod.Get, "/api/devices?includeRevoked=true", null, cloud.Pwa);
        var list = await JsonAsync(response);
        var devices = list.ValueKind == System.Text.Json.JsonValueKind.Array ? list : list.GetProperty("items");
        return devices.EnumerateArray().Single(d => d.GetProperty("id").GetString() == deviceId).GetProperty("status").GetString()!;
    }

    private static async Task<(Cli Cli, int Exit)> UnlinkAsync(Device device, params string[] options)
    {
        var cli = new Cli(device);
        var exit = await cli.RunAsync(["unlink", .. options]);
        return (cli, exit);
    }

    // What the agent leaves behind, and files of the user next to it.
    private static (string[] Agent, string[] Users) LocalFiles(Device device)
    {
        string State(string name) => Path.Combine(device.Paths.State.Value, name);
        string Config(string name) => Path.Combine(device.Paths.Config.Value, name);
        string[] agent =
        [
            State("state.db.corrupt-20260101T000000000Z"), State("state.db-journal"), State("commands.signal"),
            State("restore-0f8fad5bd9cb469fa16570867728950e.jsonl"), Path.Combine(device.Paths.Logs.Value, "agent-20260101.log"),
            Path.Combine(device.Paths.Logs.Value, "agent-20260101.2.log"), Config("ca.pem.tmp"),
        ];
        string[] users =
        [
            State("notes.txt"), State("restore-mine.txt"), Config("credential.json.bak"),
            Path.Combine(device.Paths.Logs.Value, "agent-backup.log"), Path.Combine(device.Source, "a.txt"),
            Path.Combine(device.Home, "state", "other-program.db"),
        ];
        Directory.CreateDirectory(device.Paths.Logs.Value);
        Directory.CreateDirectory(device.Paths.Config.Value);
        foreach (var path in agent.Concat(users.Where(u => !u.EndsWith("a.txt", StringComparison.Ordinal))))
            File.WriteAllText(path, "x");
        return (agent, users);
    }

    private static void AssertPurged(Device device, (string[] Agent, string[] Users) files)
    {
        Assert.All(files.Agent, f => Assert.False(File.Exists(f), f));
        Assert.False(File.Exists(Path.Combine(device.Paths.State.Value, "state.db")));
        Assert.False(File.Exists(Path.Combine(device.Paths.Config.Value, "credential.json")));
        Assert.All(files.Users, f => Assert.True(File.Exists(f), f));
    }

    [Theory]
    [InlineData(false, "relink_required")]
    [InlineData(true, "revoked")]
    public async Task Unlink_tells_the_server_and_deletes_only_what_is_the_agents(bool revoke, string status)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var id = await LinkedAsync(cloud);
        var files = LocalFiles(cloud.Device);

        var (cli, exit) = await UnlinkAsync(cloud.Device, revoke ? ["--revoke"] : []);

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal(status, await DeviceStatusAsync(cloud, id));
        AssertPurged(cloud.Device, files);
        var shown = new Cli(cloud.Device);
        Assert.Equal(CliExit.Ok, await shown.RunAsync("status"));
        Assert.Contains("sin vincular", shown.All, StringComparison.OrdinalIgnoreCase);
        var again = new Cli(cloud.Device, typed: await cloud.CodeAsync());
        Assert.True(await again.RunAsync("link", cloud.Front.Url.ToString()) == CliExit.Ok, again.All);
    }

    [Fact]
    public async Task Unlink_stops_the_background_process_first()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var id = await LinkedAsync(cloud);
        var running = cloud.Device.Agent().RunAsync(Ct);
        await UntilStateAsync(cloud.Device);

        var (cli, exit) = await UnlinkAsync(cloud.Device);

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal(BackgroundExit.Stopped, await running.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("relink_required", await DeviceStatusAsync(cloud, id));
        Assert.Null(await CredentialAsync(cloud.Device));
    }

    [Fact]
    public async Task A_lost_answer_keeps_everything_and_repeating_the_order_finishes_it()
    {
        var lose = true;
        var sent = 0;
        Cloud? cloud = null;
        cloud = await Cloud.StartAsync(fixture, async context =>
        {
            if (context.Request.Path != "/api/devices/me/unlink" || !lose)
                return false;
            sent++;
            // The server does it and the answer never arrives.
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/me/unlink")
            {
                Content = new StringContent("{\"revoke\":false}", System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            using var client = cloud!.Host.Factory.CreateClient();
            using var response = await client.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            context.Abort();
            return true;
        });
        await using var disposed = cloud;
        var id = await LinkedAsync(cloud);

        var (first, firstExit) = await UnlinkAsync(cloud.Device);
        lose = false;

        Assert.True(firstExit == CliExit.Server, first.All);
        Assert.Equal(1, sent);
        Assert.NotNull(await CredentialAsync(cloud.Device));
        Assert.Equal("relink_required", await DeviceStatusAsync(cloud, id));
        var (second, secondExit) = await UnlinkAsync(cloud.Device);
        Assert.True(secondExit == CliExit.Ok, second.All);
        Assert.Null(await CredentialAsync(cloud.Device));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_server_unlink_exits_with_2_and_only_local_only_deletes(bool localOnly)
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());

        var (cli, exit) = await UnlinkAsync(device, localOnly ? ["--local-only"] : []);

        if (localOnly)
        {
            Assert.True(exit == CliExit.Ok, cli.All);
            Assert.Contains("seguirá activo", cli.All);
            Assert.Null(await CredentialAsync(device));
        }
        else
        {
            Assert.True(exit == CliExit.Server, cli.All);
            Assert.Contains("--local-only", cli.All);
            Assert.NotNull(await CredentialAsync(device));
        }
    }

    [Fact]
    public async Task A_revoked_device_is_said_and_deleted_only_with_local_only()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var id = await LinkedAsync(cloud);
        using (var revoked = await SendAsync(cloud.Host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, cloud.Pwa))
            Assert.True(revoked.IsSuccessStatusCode, revoked.StatusCode.ToString());

        var (cli, exit) = await UnlinkAsync(cloud.Device);

        Assert.True(exit == CliExit.Relink, cli.All);
        Assert.Contains("--local-only", cli.All);
        Assert.NotNull(await CredentialAsync(cloud.Device));
        var (local, localExit) = await UnlinkAsync(cloud.Device, "--local-only");
        Assert.True(localExit == CliExit.Ok, local.All);
        Assert.Null(await CredentialAsync(cloud.Device));
    }

    [Fact]
    public async Task Revoke_and_local_only_do_not_go_together()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());

        var (cli, exit) = await UnlinkAsync(device, "--revoke", "--local-only");

        Assert.True(exit == CliExit.Usage, cli.All);
        Assert.NotNull(await CredentialAsync(device));
    }

    // XDG_* empty, "/" or a folder with other things in it: only the agent's own subfolder and names are touched.
    [Theory]
    [InlineData("")]
    [InlineData("shared")]
    public async Task Unlink_never_reaches_other_files_whatever_the_folders_are(string variable)
    {
        using var device = new Device();
        var shared = Path.Combine(device.Home, "documents");
        Directory.CreateDirectory(Path.Combine(shared, "devicecloud-agent"));
        var value = variable.Length == 0 ? "" : shared;
        var environment = new LinuxProcessEnvironment(new LinuxEnvironmentOptions
        {
            Home = device.Home,
            Variable = name => name is "XDG_STATE_HOME" or "XDG_CONFIG_HOME" ? value : null,
        });
        string[] kept = [Path.Combine(shared, "state.db"), Path.Combine(shared, "devicecloud-agent", "letter.odt")];
        foreach (var file in kept)
            await File.WriteAllTextAsync(file, "x", Ct);
        // A logs folder that is a link to the user's own logs is not entered.
        var elsewhere = Directory.CreateDirectory(Path.Combine(device.Home, "elsewhere")).FullName;
        await File.WriteAllTextAsync(Path.Combine(elsewhere, "agent-20260101.log"), "x", Ct);
        Directory.CreateDirectory(environment.Paths.State.Value);
        Directory.CreateSymbolicLink(environment.Paths.Logs.Value, elsewhere);
        var cli = new Cli(device);
        cli.Context = cli.Context with { Services = cli.Context.Services with { Environment = environment } };

        var exit = await cli.RunAsync("unlink", "--local-only");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.All(kept, k => Assert.True(File.Exists(k), k));
        Assert.True(File.Exists(Path.Combine(elsewhere, "agent-20260101.log")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void The_state_folder_is_always_an_own_subfolder(string variable)
    {
        var environment = new LinuxProcessEnvironment(new LinuxEnvironmentOptions { Home = "/home/x", Variable = _ => variable });

        Assert.EndsWith("/devicecloud-agent", environment.Paths.State.Value, StringComparison.Ordinal);
        Assert.EndsWith("/devicecloud-agent", environment.Paths.Config.Value, StringComparison.Ordinal);
    }
}
