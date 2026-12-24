using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0201: the background process, with real folders, a real state database and the real Linux adapters.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed partial class BackgroundAgentTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private sealed class Device : IDisposable
    {
        public readonly string Home = Directory.CreateTempSubdirectory("agent-home-").FullName;
        public readonly List<string> Log = [];

        public Device()
        {
            Directory.CreateDirectory(Source);
            File.WriteAllText(Path.Combine(Source, "a.txt"), "alpha");
        }

        public string Source => Path.Combine(Home, "photos");

        public Dictionary<string, string> Variables => new()
        {
            ["HOME"] = Home,
            ["XDG_STATE_HOME"] = Path.Combine(Home, "state"),
            ["XDG_CONFIG_HOME"] = Path.Combine(Home, "config"),
        };

        public LinuxProcessEnvironment Environment => new(new LinuxEnvironmentOptions { Home = Home, Variable = Variables.GetValueOrDefault });

        public AgentPaths Paths => Environment.Paths;

        public bool Logged(string part)
        {
            lock (Log)
                return Log.Exists(l => l.Contains(part, StringComparison.OrdinalIgnoreCase));
        }

        public Task SaveCredentialAsync(Uri server, string refresh, Guid deviceId, string? machineId = null) =>
            new LinuxCredentialStore(Paths.Config).SaveAsync(
                new StoredCredential(refresh, deviceId, [server.ToString()], null, machineId ?? Environment.MachineId, DateTimeOffset.UtcNow), Ct);

        public Task<SqliteAgentStateStore> ClientStateAsync() => SqliteAgentStateStore.OpenClientAsync(Paths.State);

        public BackgroundAgent Agent(
            IProcessEnvironment? environment = null, bool allowPrivileged = true, bool networkState = false,
            Func<BackgroundAgentServices, BackgroundAgentServices>? replace = null,
            Func<BackgroundAgentOptions, BackgroundAgentOptions>? tune = null)
        {
            var files = new LinuxFileSystem();
            var services = new BackgroundAgentServices(
                environment ?? Environment,
                new LinuxCredentialStore(Paths.Config),
                new LinuxCredentialStore(Paths.State),
                files,
                networkState
                    ? (_, _) => Task.FromResult(new VolumeInfo("cifs", "share", IsNetwork: true, FileIdentityStable: false))
                    : files.GetVolumeInfoAsync,
                new FakeDeviceConditions(),
                async ct => await SqliteAgentStateStore.OpenOwnerAsync(Paths.State, null, ct),
                TimeProvider.System,
                line =>
                {
                    lock (Log)
                        Log.Add(line);
                });
            var options = new BackgroundAgentOptions("devicecloud-agent-pc", "1.0.0", "linux", "x64")
            {
                AllowPrivileged = allowPrivileged,
                InstanceLockPollInterval = TimeSpan.FromMilliseconds(200),
                CommandPollInterval = TimeSpan.FromMilliseconds(200),
                RetryPause = TimeSpan.FromMilliseconds(200),
            };
            return new BackgroundAgent(replace?.Invoke(services) ?? services, tune?.Invoke(options) ?? options);
        }

        public void Dispose() => Directory.Delete(Home, recursive: true);
    }

    /// <summary>Counts the connections of a server that nobody should call.</summary>
    private sealed class Silent : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Silent() => _listener.Start();

        public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

        public bool Called => _listener.Pending();

        public void Dispose() => _listener.Stop();
    }

    // The agent is run from its own output folder: the one of the tests leaves out what ASP.NET already carries.
    private static string AgentDll()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = output.Parent!.Name;
        return Path.Combine(output.Parent.Parent!.Parent!.Parent!.Parent!.FullName,
            "src", "Agents", "DeviceCloud.Agent.Pc", "bin", configuration, output.Name, "devicecloud-agent.dll");
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < Patience, $"Timed out waiting for {what}.");
            await Task.Delay(100);
        }
    }

    private static Task UntilAsync(Func<bool> condition, string what) => UntilAsync(() => Task.FromResult(condition()), what);

    private static async Task StopAsync(CancellationTokenSource stop, Task<BackgroundExit> running)
    {
        await stop.CancelAsync();
        Assert.Equal(BackgroundExit.Stopped, await running.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task Deleting_the_lock_file_does_not_let_a_second_instance_in()
    {
        var root = Directory.CreateTempSubdirectory("dc-lock-").FullName;
        try
        {
            var options = new LinuxEnvironmentOptions { Home = root, Variable = _ => null };
            var first = new LinuxProcessEnvironment(options);
            await using var held = await first.TryAcquireInstanceLockAsync(CancellationToken.None);
            Assert.NotNull(held);
            File.Delete(first.Paths.Config.Append("agent.lock").Value);

            await using var second = await new LinuxProcessEnvironment(options).TryAcquireInstanceLockAsync(CancellationToken.None);

            Assert.Null(second);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_credential_from_another_machine_makes_no_request_and_asks_to_link_again()
    {
        using var device = new Device();
        using var server = new Silent();
        await device.SaveCredentialAsync(server.Url, "refresh", Guid.NewGuid(), machineId: "other-machine");
        using var stop = new CancellationTokenSource();

        var running = device.Agent().RunAsync(stop.Token);

        await UntilAsync(async () =>
        {
            if (!File.Exists(Path.Combine(device.Paths.State.Value, "state.db")))
                return false;
            await using var state = await device.ClientStateAsync();
            return (await state.GetStatusNotesAsync(Ct)).Any(n => n.Key == "relinkRequired");
        }, "the relink note");
        Assert.False(server.Called);
        await StopAsync(stop, running);
    }

    [Fact]
    public async Task A_second_instance_waits_without_touching_anything_and_takes_over()
    {
        using var device = new Device();
        var held = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        using var stop = new CancellationTokenSource();

        var running = device.Agent().RunAsync(stop.Token);

        await UntilAsync(() => device.Logged("otra instancia"), "the wait for the lock");
        Assert.False(Directory.Exists(device.Paths.State.Value) && Directory.EnumerateFiles(device.Paths.State.Value).Any());
        await held!.DisposeAsync();
        await UntilAsync(() => File.Exists(Path.Combine(device.Paths.State.Value, "state.db")), "the takeover");
        Assert.Null(await device.Environment.TryAcquireInstanceLockAsync(Ct));
        await StopAsync(stop, running);
    }

    [Theory]
    [InlineData(false, false, "--allow-privileged")]
    [InlineData(true, true, "red")]
    public async Task A_failed_startup_check_refuses_to_start(bool allowPrivileged, bool networkState, string explanation)
    {
        using var device = new Device();
        var environment = new FakeProcessEnvironment { IsPrivilegedUser = !networkState };

        var exit = await device.Agent(environment, allowPrivileged, networkState).RunAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackgroundExit.Refused, exit);
        Assert.True(device.Logged(explanation), string.Join('\n', device.Log));
    }

    /// <summary>The real process against the real server: takes the command of the CLI, copies, and stops on SIGTERM.</summary>
    [Fact]
    public async Task The_process_runs_a_queued_command_and_stops_on_sigterm()
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        using var process = AgentProcess.Start(device);

        // The first poll of the jobs, when the schema of the state is already there.
        await UntilAsync(() => process.HasExited || server.Front.Count("GET", "/api/backup/device/jobs", 200) >= 1, "the first poll");
        Assert.False(process.HasExited, process.Output);
        await using var state = await device.ClientStateAsync();
        var id = await AddRunNowAsync(state, "Fotos");
        await File.WriteAllTextAsync(Path.Combine(device.Paths.State.Value, CommandSignal.FileName), "");

        await UntilAsync(async () => (await state.GetCommandAsync(id, Ct))!.State is LocalCommandState.Succeeded or LocalCommandState.Failed,
            "the command");
        Assert.True((await state.GetCommandAsync(id, Ct))!.State == LocalCommandState.Succeeded, process.Output);
        // The index, not the entries of the run: those are pruned once it has finished.
        var copied = Assert.Single(await state.GetIndexEntriesAsync(server.JobId, "Fotos", Ct));
        Assert.Equal(("a.txt", IndexEntryState.Confirmed), (copied.RelativePath, copied.State));
        Assert.DoesNotContain(server.RefreshToken, process.Output, StringComparison.Ordinal);
        // Field 19 of the stat of the process, counted after the name in parentheses.
        var stat = await File.ReadAllTextAsync($"/proc/{process.Id}/stat");
        Assert.True(int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[16], System.Globalization.CultureInfo.InvariantCulture) > 0, stat);

        await process.TerminateAsync();
        Assert.True(process.ExitCode == 0, process.Output);
    }

    private sealed class Sink : ICredentialSink
    {
        public DeviceCredential? Stored;

        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(Stored);

        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
        {
            Stored = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct)
        {
            Stored = null;
            return Task.CompletedTask;
        }
    }
}
