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

    internal sealed class Device : IDisposable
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

        /// <summary>Null until the agent has created the schema: the file alone appears before it.</summary>
        public async Task<SqliteAgentStateStore?> TryClientStateAsync()
        {
            try
            {
                return await ClientStateAsync();
            }
            catch (AgentStateUnavailableException)
            {
                return null;
            }
        }

        public BackgroundAgent Agent(
            IProcessEnvironment? environment = null, bool allowPrivileged = true, bool networkState = false, TimeSpan? updateCheck = null,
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
                UpdateCheckInterval = updateCheck ?? TimeSpan.FromHours(24),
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
            await using var state = await device.TryClientStateAsync();
            return state is not null && (await state.GetStatusNotesAsync(Ct)).Any(n => n.Key == "relinkRequired");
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
        var database = $"background_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var polls = 0;
        await using var front = await Front.StartAsync(host, context =>
        {
            if (context.Request.Path == "/api/backup/device/jobs")
                Interlocked.Increment(ref polls);
            return Task.FromResult(false);
        });
        using var device = new Device();
        Process? process = null;
        var output = new List<string>();
        try
        {
            var server = front.Url;
            await SeedUserAsync(host, "root", IdentityRole.Superadmin);
            var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
            await using (var scope = host.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);
            var pwa = await LoginAsync(host, "lucia");
            var root = await LoginAsync(host, "root");
            var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
            var sink = new Sink();
            using var channel = new DeviceCloudChannel(
                new DeviceCloudClientOptions([server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null), sink);
            var linked = await channel.Session.LinkAsync(server, (await JsonAsync(code)).GetProperty("code").GetString()!, "Portátil", "linux", Ct);
            var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Docs", ownerUserId = lucia }, root);
            var job = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = linked.DeviceId, name = "Fotos", targetFolderId = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid(),
                sources = new[] { new { name = "Fotos", clientPath = device.Source } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "propagate",
            }, pwa);
            Assert.Equal(HttpStatusCode.Created, job.StatusCode);
            var credential = sink.Stored!;
            await device.SaveCredentialAsync(server, credential.RefreshToken, credential.DeviceId);

            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in (string[])[AgentDll(), "run", "--background", "--allow-privileged"])
                start.ArgumentList.Add(argument);
            foreach (var (key, value) in device.Variables)
                start.Environment[key] = value;
            process = Process.Start(start)!;
            void Keep(object _, DataReceivedEventArgs e)
            {
                lock (output)
                    output.Add(e.Data ?? "");
            }

            process.OutputDataReceived += Keep;
            process.ErrorDataReceived += Keep;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            string Output()
            {
                lock (output)
                    return string.Join('\n', output);
            }

            // The first poll of the jobs: the schema of the state is there by then, unlike when the file has just appeared.
            await UntilAsync(() => process.HasExited || Volatile.Read(ref polls) > 0, "the first poll");
            Assert.False(process.HasExited, Output());
            var id = Guid.NewGuid();
            await using var state = await device.ClientStateAsync();
            await state.AddCommandAsync(new LocalCommand(id, LocalCommandKind.RunNow,
                JsonSerializer.Serialize(new RunNowArgs("Fotos"), ProtocolJson.Options), LocalCommandState.Queued, null, null,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Environment.ProcessId), Ct);
            await File.WriteAllTextAsync(Path.Combine(device.Paths.State.Value, CommandSignal.FileName), "");

            await UntilAsync(async () => (await state.GetCommandAsync(id, Ct))!.State is LocalCommandState.Succeeded or LocalCommandState.Failed,
                "the command");
            Assert.True((await state.GetCommandAsync(id, Ct))!.State == LocalCommandState.Succeeded, Output());
            // The index, not the entries of the run: those are pruned once it has finished.
            var copied = Assert.Single(await state.GetIndexEntriesAsync((await state.GetJobCopiesAsync(Ct))[0].JobId, "Fotos", Ct));
            Assert.Equal(("a.txt", IndexEntryState.Confirmed), (copied.RelativePath, copied.State));
            Assert.DoesNotContain(credential.RefreshToken, Output(), StringComparison.Ordinal);
            // Field 19 of the stat of the process, counted after the name in parentheses.
            var stat = await File.ReadAllTextAsync($"/proc/{process.Id}/stat");
            Assert.True(int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[16], System.Globalization.CultureInfo.InvariantCulture) > 0, stat);

            using (var kill = Process.Start("kill", ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
                await kill.WaitForExitAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(process.ExitCode == 0, Output());

            var latest = (await new LinuxCredentialStore(device.Paths.Config).LoadAsync(Ct))!.RefreshToken;
            AssertLogs(device.Paths.Logs, [credential.RefreshToken, latest, "eyJ"]);
        }
        finally
        {
            if (process is { HasExited: false })
                process.Kill();
            await host.DisposeAsync();
            await host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    // Issue 0219: what the real process leaves in logs/ after linking, refreshing and a run.
    private static void AssertLogs(LocalPath logs, string[] secrets)
    {
        const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.True(Directory.Exists(logs.Value), "No log folder.");
        var files = Directory.GetFiles(logs.Value, "agent-*.log");
        Assert.NotEmpty(files);
        Assert.Equal(0, (int)(File.GetUnixFileMode(logs.Value) & Others));
        Assert.All(files, file => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file)));
        var text = string.Concat(files.Select(File.ReadAllText));
        Assert.Contains("Application is shutting down", text, StringComparison.Ordinal);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
    }

    /// <summary>A loopback socket in front of the in-process server, so that another process can reach it.</summary>
    internal sealed class Front(WebApplication app, HttpClient inner) : IAsyncDisposable
    {
        public Uri Url => new(app.Urls.First());

        public static async Task<Front> StartAsync(OidcTestHost host, Func<HttpContext, Task<bool>>? answered = null)
        {
            var inner = new HttpClient(host.Factory.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost") };
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.Run(async context =>
            {
                if (answered is not null && await answered(context))
                    return;
                using var request = new HttpRequestMessage(
                    new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString.ToString());
                var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted);
                if (body.Length > 0 || context.Request.ContentType is not null)
                    request.Content = new ByteArrayContent(body.ToArray());
                foreach (var (name, values) in context.Request.Headers)
                {
                    if (name is "Host" or "Content-Length" or "Connection" or "Transfer-Encoding")
                        continue;
                    if (!request.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
                        request.Content?.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
                }

                using var response = await inner.SendAsync(request, context.RequestAborted);
                context.Response.StatusCode = (int)response.StatusCode;
                foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
                {
                    if (name is not ("Transfer-Encoding" or "Connection"))
                        context.Response.Headers[name] = values.ToArray();
                }

                if (response.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotModified))
                    await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            });
            await app.StartAsync();
            return new Front(app, inner);
        }

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            inner.Dispose();
        }
    }

    internal sealed class Sink : ICredentialSink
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
