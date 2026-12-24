using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using DeviceCloud.Agent.Pc;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

public sealed partial class BackgroundAgentTests
{
    private sealed class Cli
    {
        public readonly StringWriter Out = new();
        public readonly StringWriter Error = new();
        public CliContext Context;

        public Cli(Device device, string? typed = null, TimeSpan? answer = null)
        {
            var files = new LinuxFileSystem();
            var services = new BackgroundAgentServices(
                device.Environment, new LinuxCredentialStore(device.Paths.Config), new LinuxCredentialStore(device.Paths.State),
                files, files.GetVolumeInfoAsync, new FakeDeviceConditions(),
                async ct => await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, ct),
                TimeProvider.System, _ => { })
            {
                ReadServerCa = ct => File.ReadAllTextAsync(Path.Combine(device.Paths.Config.Value, "ca.pem"), ct),
                TrashBin = new LinuxTrashBin(),
            };
            var options = new BackgroundAgentOptions("devicecloud-agent-pc", "1.0.0", "linux", "x64")
            {
                AllowPrivileged = true,
                InstanceLockPollInterval = TimeSpan.FromMilliseconds(200),
                CommandPollInterval = TimeSpan.FromMilliseconds(200),
                RetryPause = TimeSpan.FromMilliseconds(200),
            };
            Context = new CliContext(services, options, TextWriter.Synchronized(Out), TextWriter.Synchronized(Error))
            {
                OpenClientState = async ct => await SqliteAgentStateStore.OpenClientAsync(device.Paths.State, null, ct),
                SaveServerCa = (pem, ct) => File.WriteAllTextAsync(Path.Combine(device.Paths.Config.Value, "ca.pem"), pem, ct),
                ReadSecret = _ => Task.FromResult(typed),
                BackgroundAnswer = answer ?? TimeSpan.FromSeconds(10),
                CurrentDirectory = device.Home,
                TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"),
            };
        }

        public Task<int> RunAsync(params string[] args) => RunAsync(CancellationToken.None, args);

        public async Task<int> RunAsync(CancellationToken ct, params string[] args) =>
            await CliApplication.RunAsync(args, Context, ct).WaitAsync(Patience);

        /// <summary>For commands that may never end: cancelled as with Ctrl+C.</summary>
        public async Task<int> RunUntilAsync(CancellationToken ct, params string[] args) =>
            await CliApplication.RunAsync(args, Context, ct).WaitAsync(Patience);

        public string All => Out.ToString() + Error;
    }

    private sealed class SpyWatcher : IChangeWatcher
    {
        public int Watched;

        public IChangeSubscription Watch(LocalPath root)
        {
            Interlocked.Increment(ref Watched);
            return new Subscription();
        }

        private sealed class Subscription : IChangeSubscription
        {
            public ChangeBatch Drain() => new([], Overflowed: false);

            public void Dispose()
            {
            }
        }
    }

    private sealed class Cloud : IAsyncDisposable
    {
        public required OidcTestHost Host;
        public required Front Front;
        public required Device Device;
        public required Guid Lucia;
        public required string Pwa;

        public static async Task<Cloud> StartAsync(
            IdentityDatabaseFixture fixture, Func<HttpContext, Task<bool>>? answered = null, (string Key, string Value)? setting = null)
        {
            var database = $"cli_{Guid.NewGuid():N}";
            await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
            {
                await admin.OpenAsync(Ct);
                await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
                await create.ExecuteNonQueryAsync(Ct);
            }

            var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
            if (setting is { } extra)
                settings[extra.Key] = extra.Value;
            var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings);
            var front = await Front.StartAsync(host, answered);
            await SeedUserAsync(host, "root", IdentityRole.Superadmin);
            var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
            await using (var scope = host.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);
            return new Cloud { Host = host, Front = front, Device = new Device(), Lucia = lucia, Pwa = await LoginAsync(host, "lucia") };
        }

        public async Task<string> CodeAsync()
        {
            var code = await SendAsync(Host, HttpMethod.Post, "/api/devices/link-codes", null, Pwa);
            return (await JsonAsync(code)).GetProperty("code").GetString()!;
        }

        public async Task<string> RelinkCodeAsync(Guid deviceId)
        {
            // A relink code is only good for a Device that has to be linked again (Q34).
            using var forced = await SendAsync(Host, HttpMethod.Post, $"/api/devices/{deviceId}/force-relink", null, Pwa);
            Assert.True(forced.IsSuccessStatusCode, forced.StatusCode.ToString());
            var code = await SendAsync(Host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId }, Pwa);
            return (await JsonAsync(code)).GetProperty("code").GetString()!;
        }

        public async Task AddJobAsync(Guid deviceId, string name, string spaceName = "Docs")
        {
            var root = await LoginAsync(Host, "root");
            var space = await SendAsync(Host, HttpMethod.Post, "/api/spaces", new { name = spaceName, ownerUserId = Lucia }, root);
            var job = await SendAsync(Host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId, name, targetFolderId = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid(),
                sources = new[] { new { name, clientPath = Device.Source } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "propagate",
            }, Pwa);
            Assert.Equal(HttpStatusCode.Created, job.StatusCode);
        }

        public async ValueTask DisposeAsync()
        {
            await Front.DisposeAsync();
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            Device.Dispose();
        }
    }

    private static async Task<StoredCredential?> CredentialAsync(Device device) =>
        await new LinuxCredentialStore(device.Paths.Config).LoadAsync(Ct);

    [Fact]
    public async Task Linking_with_a_typed_code_saves_the_credential_and_shows_the_device()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString(), "--name", "Portatil de Lucia");

        Assert.True(exit == CliExit.Ok, cli.All);
        var credential = await CredentialAsync(cloud.Device);
        Assert.Equal(cloud.Device.Environment.MachineId, credential!.MachineId);
        Assert.Contains(credential.DeviceId.ToString(), cli.Out.ToString());
        Assert.DoesNotContain(credential.RefreshToken, cli.All);
    }

    [Fact]
    public async Task An_expired_or_unknown_code_exits_with_2_and_saves_nothing()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var cli = new Cli(cloud.Device, typed: "ABCD-EFGH");

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString());

        Assert.True(exit == CliExit.Server, cli.All);
        Assert.Contains("caducado", cli.Error.ToString());
        Assert.Null(await CredentialAsync(cloud.Device));
    }

    [Fact]
    public async Task Linking_while_the_background_process_runs_makes_it_connect_with_the_new_credential()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await using var agent = await Running.StartAsync(cloud.Device);
        await UntilNoteAsync(agent.State, "relinkRequired");
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString());

        Assert.True(exit == CliExit.Ok, cli.All);
        var linked = (await CredentialAsync(cloud.Device))!.DeviceId.ToString();
        await UntilAsync(async () => await agent.State.GetConfigAsync(AgentConfigKeys.DeviceId, Ct) == linked, "the new device");
        await UntilNoteAsync(agent.State, "relinkRequired", present: false);
    }

    private static Func<HttpContext, Task<bool>> Upgrade(string prefix) => async context =>
    {
        if (!context.Request.Path.StartsWithSegments(prefix))
            return false;
        context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsync("""{"code":"protocol_unsupported","minimum":7,"current":9,"detail":"do-not-print"}""");
        return true;
    };

    [Theory]
    [InlineData("/connect", false)]
    [InlineData("/api", false)]
    [InlineData("/api", true)]
    public async Task Link_with_an_unsupported_protocol_exits_with_5_and_explains_it(string refused, bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await using var front = await Front.StartAsync(cloud.Host, Upgrade(refused));
        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;
        if (agent is not null)
            await UntilNoteAsync(agent.State, "relinkRequired");
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());

        var exit = await cli.RunAsync("link", front.Url.ToString());

        Assert.True(exit == CliExit.ProtocolUnsupported, $"exit {exit}: {cli.All}");
        Assert.Contains("protocolo mínimo 7, actual 9", cli.Error.ToString());
        Assert.DoesNotContain("do-not-print", cli.All);
        // Only the exchange itself leaves the device unlinked.
        Assert.Equal(refused == "/connect", await CredentialAsync(cloud.Device) is null);
    }

    private sealed class FailingStore(ICredentialStore inner) : ICredentialStore
    {
        public Task<StoredCredential?> LoadAsync(CancellationToken ct) => inner.LoadAsync(ct);

        public Task SaveAsync(StoredCredential credential, CancellationToken ct) => throw new IOException("No space left on device");

        public Task DeleteAsync(CancellationToken ct) => inner.DeleteAsync(ct);

        public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) => inner.CheckAsync(ct);
    }

    [Fact]
    public async Task A_credential_that_cannot_be_saved_says_the_code_is_spent_and_how_to_go_on()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());
        cli.Context = cli.Context with
        {
            Services = cli.Context.Services with { Credentials = new FailingStore(cli.Context.Services.Credentials) },
        };

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString());

        Assert.True(exit == CliExit.Usage, $"exit {exit}: {cli.All}");
        Assert.Contains("El código ya se ha usado", cli.Error.ToString());
        Assert.Contains("genera otro", cli.Error.ToString());
        Assert.Contains("No space left on device", cli.Error.ToString());
    }

    [Fact]
    public async Task The_root_certificate_file_and_its_folder_are_born_private()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Unix permissions.");
        var root = Directory.CreateTempSubdirectory("dc-private-").FullName;
        try
        {
            var folder = Path.Combine(root, "config");
            var path = Path.Combine(folder, "ca.pem.tmp");
            await using var file = PrivateFile.Create(path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Link_exits_with_3_while_another_command_line_holds_the_lock()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        await using (await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
        {
        }

        await using var held = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        var cli = new Cli(device, typed: "ABCD-EFGH", answer: TimeSpan.FromSeconds(1));

        var exit = await cli.RunAsync("link", "http://127.0.0.1:1");

        Assert.True(exit == CliExit.Busy, cli.All);
        Assert.Contains("ya hay un agente en marcha", cli.Error.ToString());
        Assert.Equal("refresh", (await CredentialAsync(device))!.RefreshToken);
    }

    [Fact]
    public async Task Status_without_network_shows_the_copy_and_says_there_is_no_connection()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh-secret", Guid.NewGuid());
        var job = Guid.NewGuid();
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
        {
            var json = $$"""
                {"id":"{{job}}","name":"Fo\u0007tos","revision":1,"enabled":true,"deviceRootNodeId":"{{Guid.NewGuid()}}","deleteMode":"propagate",
                 "schedule":{"kind":"interval","intervalMinutes":60,"timeZone":"Europe/Madrid","wifiOnly":false,"chargingOnly":false},
                 "sources":[{"name":"Fotos","clientPath":"/x"}],"runRequested":false}
                """;
            await state.ReplaceJobCopiesAsync([new JobCopy(job, 1, true, json, DateTimeOffset.UtcNow)], null, Ct);
            await state.SaveStatusNoteAsync(new StatusNote($"source_suspicious_empty:{job:D}:Fotos", StatusSeverity.Warning, "{}", DateTimeOffset.UtcNow), Ct);
        }

        var cli = new Cli(device);

        var exit = await cli.RunAsync("status", "--json");

        Assert.True(exit == CliExit.Ok, cli.All);
        var status = JsonNode.Parse(cli.Out.ToString())!;
        Assert.False((bool)status["serverReachable"]!);
        Assert.False((bool)status["backgroundRunning"]!);
        Assert.Equal(job.ToString(), (string?)status["jobs"]![0]!["id"]);
        Assert.Contains("PWA", (string?)status["notes"]![0]!["message"]);
        Assert.DoesNotContain("refresh-secret", cli.All);

        var text = new Cli(device);
        await text.RunAsync("status");
        Assert.Contains("Fo?tos", text.Out.ToString());
        Assert.Contains("Sin conexión", text.Out.ToString());
    }

    [Fact]
    public async Task Run_now_is_refused_with_5_without_queueing_while_the_protocol_is_not_supported()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
        await state.SaveStatusNoteAsync(new StatusNote("protocolUnsupported", StatusSeverity.Error,
            """{"minimum":7,"current":9,"detail":"do-not-print"}""", DateTimeOffset.UtcNow), Ct);
        await using var held = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        var cli = new Cli(device);

        var exit = await cli.RunAsync("run-now");

        Assert.True(exit == CliExit.ProtocolUnsupported, cli.All);
        Assert.Contains("7", cli.Error.ToString());
        Assert.DoesNotContain("do-not-print", cli.All);
        Assert.Empty(await state.GetCommandsAsync(LocalCommandState.Queued, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_now_waits_for_the_report_with_and_without_a_background_process(bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var device = cloud.Device;
        var link = new Cli(device, typed: await cloud.CodeAsync());
        Assert.True(await link.RunAsync("link", cloud.Front.Url.ToString()) == CliExit.Ok, link.All);
        await cloud.AddJobAsync((await CredentialAsync(device))!.DeviceId, "Fotos");
        await using var agent = background ? await Running.StartAsync(device) : null;
        if (agent is not null)
            await UntilAsync(async () => (await agent.State.GetJobCopiesAsync(Ct)).Count == 1, "the copy of the jobs");
        var cli = new Cli(device);
        var watcher = new SpyWatcher();
        cli.Context = cli.Context with { Services = cli.Context.Services with { ChangeWatcher = watcher } };
        if (!background)
        {
            // Left by an older version of the agent: in the foreground it must not stop this run.
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
            await state.SaveStatusNoteAsync(new StatusNote("protocolUnsupported", StatusSeverity.Error,
                """{"minimum":7,"current":9}""", DateTimeOffset.UtcNow.AddDays(-1)), Ct);
        }

        var exit = await cli.RunAsync("run-now", "Fotos", "--wait");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Contains("Fotos: completada", cli.Out.ToString());
        Assert.Equal(0, watcher.Watched);
    }

    [Fact]
    public async Task Run_now_in_the_foreground_without_server_exits_with_2_and_leaves_nothing_queued()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        var cli = new Cli(device);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var exit = await cli.RunUntilAsync(stop.Token, "run-now");

        Assert.True(exit == CliExit.Server, $"exit {exit}: {cli.All}");
        Assert.Contains("No se puede conectar", cli.Error.ToString());
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
        Assert.Empty(await state.GetCommandsAsync(LocalCommandState.Queued, Ct));
    }

    [Fact]
    public async Task Run_now_wait_says_there_is_no_connection_and_keeps_waiting()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        await using var agent = await Running.StartAsync(device);
        var cli = new Cli(device);
        using var stop = new CancellationTokenSource();

        var running = cli.RunUntilAsync(stop.Token, "run-now", "--wait");
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20) && !cli.All.Contains("No se puede conectar", StringComparison.Ordinal))
            await Task.Delay(100, Ct);
        var stillWaiting = !running.IsCompleted;
        var said = cli.All;
        await stop.CancelAsync();

        Assert.Contains("No se puede conectar", said);
        Assert.True(stillWaiting, said);
        Assert.Equal(CliExit.Interrupted, await running);
    }

    [Fact]
    public async Task A_revoked_device_makes_run_now_exit_with_4()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
            await state.SetConfigAsync(new Dictionary<string, string?> { [AgentConfigKeys.CredentialState] = "RelinkRequired" }, Ct);
        var cli = new Cli(device);

        var exit = await cli.RunAsync("run-now");

        Assert.True(exit == CliExit.Relink, cli.All);
        Assert.Contains("vincular", cli.Error.ToString());
    }

    private sealed class FakeStartup(StartupRegistrationState after) : IStartupRegistration
    {
        public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct) => Task.FromResult(after);

        public Task RegisterAsync(LocalPath executable, CancellationToken ct) => Task.CompletedTask;

        public Task UnregisterAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(StartupRegistrationStatus.Registered, null, CliExit.Ok)]
    [InlineData(StartupRegistrationStatus.Registered, "arranca solo con la sesión", CliExit.Ok)]
    [InlineData(StartupRegistrationStatus.Unavailable, "no hay systemd de usuario", CliExit.Usage)]
    public async Task Startup_enable_says_enabled_only_when_it_is_and_shows_the_warning(
        StartupRegistrationStatus status, string? warning, int expected)
    {
        using var device = new Device();
        var cli = new Cli(device);
        cli.Context = cli.Context with { Startup = new FakeStartup(new StartupRegistrationState(status, Warning: warning)) };

        var exit = await cli.RunAsync("startup", "enable");

        Assert.True(exit == expected, cli.All);
        Assert.Equal(expected == CliExit.Ok, cli.Out.ToString().Contains("Arranque automático activado.", StringComparison.Ordinal));
        if (warning is not null)
            Assert.Contains(warning, cli.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_typed_code_is_not_in_the_command_line_of_the_real_process()
    {
        using var device = new Device();
        using var server = new Silent();
        var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])[AgentDll(), "link", server.Url.ToString(), "--allow-privileged"])
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in device.Variables)
            start.Environment[key] = value;
        using var process = Process.Start(start)!;
        try
        {
            await process.StandardInput.WriteLineAsync("SECRET-CODE");
            process.StandardInput.Close();
            await UntilAsync(() => server.Called || process.HasExited, "the token request");
            Assert.False(process.HasExited, "exited early");
            Assert.DoesNotContain("SECRET-CODE", await File.ReadAllTextAsync($"/proc/{process.Id}/cmdline"));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }
}
