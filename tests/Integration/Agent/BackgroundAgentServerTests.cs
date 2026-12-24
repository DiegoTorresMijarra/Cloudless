using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0201: the background process against the real server, with the faults injected on the way to it.</summary>
public sealed partial class BackgroundAgentTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    private static BackgroundAgentOptions Quick(BackgroundAgentOptions options) => options with
    {
        Scheduler = new() { TickInterval = Short, JobsPollInterval = TimeSpan.FromMilliseconds(400) },
    };

    private static async Task<Guid> AddRunNowAsync(IAgentStateStore state, string? job)
    {
        var id = Guid.NewGuid();
        await state.AddCommandAsync(new LocalCommand(id, LocalCommandKind.RunNow,
            JsonSerializer.Serialize(new RunNowArgs(job), ProtocolJson.Options), LocalCommandState.Queued, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Environment.ProcessId), Ct);
        return id;
    }

    private static async Task CancelCommandAsync(IAgentStateStore state, Guid id) =>
        Assert.True(await state.UpdateCommandAsync(
            (await state.GetCommandAsync(id, Ct))! with { State = LocalCommandState.Cancelled, UpdatedAt = DateTimeOffset.UtcNow }, Ct));

    // A new Job waits for its pauta: the first Run is asked for.
    private static async Task FirstRunAsync(IAgentStateStore state) =>
        await UntilStateAsync(state, await AddRunNowAsync(state, "Fotos"), LocalCommandState.Succeeded);

    private static Task UntilStateAsync(IAgentStateStore state, Guid command, LocalCommandState expected) => UntilAsync(
        async () => (await state.GetCommandAsync(command, Ct))!.State == expected, $"the command to be {expected}");

    private static Task UntilNoteAsync(IAgentStateStore state, string key, bool present = true) => UntilAsync(
        async () => (await state.GetStatusNotesAsync(Ct)).Any(n => n.Key == key) == present, $"the note {key} ({present})");

    private static void AddFiles(Device device, int count)
    {
        for (var i = 0; i < count; i++)
            File.WriteAllText(Path.Combine(device.Source, $"big{i}.bin"), new string((char)('b' + i), 200_000));
    }

    /// <summary>An agent running in this process against the server, with the client's view of its state.</summary>
    private sealed class Running : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task<BackgroundExit>? _task;

        public SqliteAgentStateStore State { get; private set; } = null!;

        public static async Task<Running> StartAsync(Device device, BackgroundAgent? agent = null)
        {
            var running = new Running { };
            running._task = (agent ?? device.Agent(tune: Quick)).RunAsync(running._stop.Token);
            SqliteAgentStateStore? state = null;
            await UntilAsync(async () => (state = await device.TryClientStateAsync()) is not null, "the state database");
            running.State = state!;
            return running;
        }

        public async Task StopAsync()
        {
            if (_task is null)
                return;
            var task = _task;
            _task = null;
            await BackgroundAgentTests.StopAsync(_stop, task);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await State.DisposeAsync();
            _stop.Dispose();
        }
    }

    [Fact]
    public async Task Without_a_connection_the_queue_is_still_served()
    {
        using var device = new Device();
        var link = new Handler(LocalCommandKind.Link);
        await using var agent = await Running.StartAsync(
            device, device.Agent(replace: s => s with { CommandHandlers = [link] }, tune: Quick));
        await UntilNoteAsync(agent.State, "relinkRequired");
        var run = await AddRunNowAsync(agent.State, null);
        var id = Guid.NewGuid();
        await agent.State.AddCommandAsync(new LocalCommand(id, LocalCommandKind.Link, "{}", LocalCommandState.Queued, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Environment.ProcessId), Ct);

        await UntilAsync(() => link.Handled.Contains(id), "the link command");
        Assert.Equal(LocalCommandState.Queued, (await agent.State.GetCommandAsync(run, Ct))!.State);
        await CancelCommandAsync(agent.State, run);
    }

    private sealed class Handler(LocalCommandKind kind) : ILocalCommandHandler
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<Guid> Handled = [];

        public LocalCommandKind Kind => kind;

        public Task HandleAsync(LocalCommand command, CancellationToken ct)
        {
            Handled.Add(command.Id);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_sources_are_watched_while_the_process_runs_and_what_changes_is_still_backed_up()
    {
        using var device = new Device();
        AddFiles(device, 1);
        await using var server = await Server.StartAsync(fixture, device);
        var watcher = new RecordingWatcher();
        await using var agent = await Running.StartAsync(
            device, device.Agent(replace: s => s with { ChangeWatcher = watcher }, tune: Quick));
        await FirstRunAsync(agent.State);
        Assert.Equal([device.Source], watcher.Roots);

        var folder = Directory.CreateDirectory(Path.Combine(device.Source, "nueva")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "dentro.txt"), "nuevo", Ct);
        await FirstRunAsync(agent.State);

        Assert.Contains(await agent.State.GetIndexEntriesAsync(server.JobId, "Fotos", Ct),
            e => e is { RelativePath: "nueva/dentro.txt", State: IndexEntryState.Confirmed });
        Assert.Equal([device.Source], watcher.Roots);
        await agent.StopAsync();
        Assert.Equal(0, watcher.Alive);
    }

    private sealed class RecordingWatcher : IChangeWatcher
    {
        private readonly LinuxChangeWatcher _inner = new();
        private int _alive;

        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Roots = [];

        public int Alive => Volatile.Read(ref _alive);

        public IChangeSubscription Watch(LocalPath root)
        {
            Roots.Enqueue(root.Value);
            Interlocked.Increment(ref _alive);
            return new Subscription(this, _inner.Watch(root));
        }

        private sealed class Subscription(RecordingWatcher owner, IChangeSubscription inner) : IChangeSubscription
        {
            public ChangeBatch Drain() => inner.Drain();

            public void Dispose()
            {
                inner.Dispose();
                Interlocked.Decrement(ref owner._alive);
            }
        }
    }

    [Fact]
    public async Task A_run_now_asked_for_during_a_run_opens_another_one()
    {
        using var device = new Device();
        AddFiles(device, 6);
        await using var server = await Server.StartAsync(fixture, device);
        server.Front.HoldUploads();
        await using var agent = await Running.StartAsync(device);
        var earlier = await AddRunNowAsync(agent.State, "Fotos");
        await UntilAsync(() => server.Front.Held > 0, "an upload in progress");

        var id = await AddRunNowAsync(agent.State, "Fotos");
        await UntilAsync(() => device.Logged($"Orden {id} en curso"), "the command to be taken");
        server.Front.Release();

        await UntilStateAsync(agent.State, earlier, LocalCommandState.Succeeded);
        await UntilStateAsync(agent.State, id, LocalCommandState.Succeeded);
        Assert.Equal(2, server.Front.Count("POST", "/api/backup/runs"));
    }

    [Fact]
    public async Task A_forced_cut_leaves_the_run_to_be_resumed_and_a_resumed_run_does_not_satisfy_a_later_command()
    {
        using var device = new Device();
        AddFiles(device, 2);
        await using var server = await Server.StartAsync(fixture, device);
        server.Front.HoldUploads();
        await using (var first = await Running.StartAsync(
            device, device.Agent(tune: o => Quick(o) with { StopTimeout = TimeSpan.FromMilliseconds(500) })))
        {
            await AddRunNowAsync(first.State, "Fotos");
            await UntilAsync(() => server.Front.Held > 0, "an upload in progress");
            var watch = Stopwatch.StartNew();
            await first.StopAsync();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The stop took {watch.Elapsed}.");
            Assert.Null((await first.State.GetLatestRunAsync(server.JobId, Ct))!.FinishedAt);
        }

        server.Front.Release();
        await using var state = await device.ClientStateAsync();
        var id = await AddRunNowAsync(state, "Fotos");
        await using var second = await Running.StartAsync(device);

        await UntilStateAsync(second.State, id, LocalCommandState.Succeeded);
        Assert.Equal(2, server.Front.Count("POST", "/complete", 200));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Cancelling_a_command_cancels_its_run_here_and_in_the_server(int failures)
    {
        using var device = new Device();
        AddFiles(device, 6);
        await using var server = await Server.StartAsync(fixture, device);
        await using var agent = await Running.StartAsync(device);
        await FirstRunAsync(agent.State);
        for (var i = 0; i < 6; i++)
            File.WriteAllText(Path.Combine(device.Source, $"new{i}.bin"), new string((char)('n' + i), 200_000));
        server.Front.HoldUploads();
        server.Front.Fail("/cancel", failures);
        var id = await AddRunNowAsync(agent.State, "Fotos");
        await UntilAsync(() => server.Front.Held > 0, "an upload of the command");

        await CancelCommandAsync(agent.State, id);
        await UntilAsync(() => device.Logged($"Orden {id} cancelada"), "the cancellation to be seen");
        server.Front.Release();

        await UntilAsync(() => server.Front.Count("POST", "/cancel", 204) == 1, "the run to be cancelled in the server");
        await UntilAsync(async () => (await agent.State.GetLatestRunAsync(server.JobId, Ct))!.Phase == LocalRunPhase.Cancelled,
            "the local run to be cancelled");
        Assert.Equal(failures + 1, server.Front.Count("POST", "/cancel"));
        // Nor is another run opened in its place by the pass that found it still open.
        var jobsAsked = server.Front.Count("GET", "/api/backup/device/jobs");
        await UntilAsync(() => server.Front.Count("GET", "/api/backup/device/jobs") >= jobsAsked + 3, "three more polls");
        // Those of the first run and of the command.
        Assert.Equal(2, server.Front.Count("POST", "/api/backup/runs", 201));
        Assert.Equal(1, server.Front.Count("POST", "/complete", 200));
    }

    [Theory]
    [InlineData(LocalRunPhase.Failed, "IOException", "Failed")]
    [InlineData(LocalRunPhase.Cancelled, "user", "RunEnded")]
    [InlineData(LocalRunPhase.Done, null, "Completed")]
    public async Task After_a_restart_the_result_of_a_command_is_that_of_its_run(LocalRunPhase phase, string? reason, string status)
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        await using (var first = await Running.StartAsync(device))
            await FirstRunAsync(first.State);
        Guid id;
        await using (var owner = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
        {
            id = await AddRunNowAsync(owner, "Fotos");
            await owner.UpdateCommandAsync((await owner.GetCommandAsync(id, Ct))! with { State = LocalCommandState.Running }, Ct);
            var run = (await owner.GetLatestRunAsync(server.JobId, Ct))!;
            await owner.SaveRunAsync(run with
            {
                Id = Guid.NewGuid(), ServerRunId = null, Phase = phase, EndReason = reason,
                StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow,
            }, Ct);
        }

        await using var second = await Running.StartAsync(device);

        await UntilStateAsync(second.State, id, status == "Completed" ? LocalCommandState.Succeeded : LocalCommandState.Failed);
        var result = JsonNode.Parse((await second.State.GetCommandAsync(id, Ct))!.ResultJson!)!["runs"]![0]!;
        Assert.Equal(status, (string?)result["status"]);
    }

    [Theory]
    [InlineData(false, "job_disabled")]
    [InlineData(true, "job_not_found")]
    public async Task A_running_command_of_a_job_that_goes_away_is_closed(bool removed, string code)
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        await using var agent = await Running.StartAsync(device);
        await FirstRunAsync(agent.State);
        server.Front.Unavailable("GET", "/api/backup/protocol");
        var id = await AddRunNowAsync(agent.State, "Fotos");
        await UntilStateAsync(agent.State, id, LocalCommandState.Running);

        server.Front.RewriteJobs(jobs =>
        {
            if (removed)
                jobs.Clear();
            else
                jobs[0]!["enabled"] = false;
        });

        await UntilStateAsync(agent.State, id, LocalCommandState.Failed);
        Assert.Contains(code, (await agent.State.GetCommandAsync(id, Ct))!.ResultJson);
    }

    [Fact]
    public async Task A_rejected_command_fails_with_a_note_and_is_not_tried_again()
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        await using var agent = await Running.StartAsync(device);
        await FirstRunAsync(agent.State);
        server.Front.Reject("job_not_authorized");

        var id = await AddRunNowAsync(agent.State, "Fotos");

        await UntilStateAsync(agent.State, id, LocalCommandState.Failed);
        await UntilNoteAsync(agent.State, $"runRejected:{server.JobId}");
        var jobsAsked = server.Front.Count("GET", "/api/backup/device/jobs");
        await UntilAsync(() => server.Front.Count("GET", "/api/backup/device/jobs") >= jobsAsked + 3, "three more polls");
        Assert.Equal(1, server.Front.Count("POST", "/api/backup/runs", 403));
    }

    [Fact]
    public async Task An_unreadable_schedule_is_noted_until_it_is_fixed()
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        server.Front.RewriteJobs(jobs =>
        {
            jobs[0]!["schedule"]!["kind"] = "cron";
            jobs[0]!["schedule"]!["cron"] = "not a cron";
        });
        await using var agent = await Running.StartAsync(device);

        await UntilNoteAsync(agent.State, $"unreadableSchedule:{server.JobId}");
        server.Front.RewriteJobs(jobs => jobs[0]!["revision"] = 99);
        await UntilNoteAsync(agent.State, $"unreadableSchedule:{server.JobId}", present: false);
    }

    [Fact]
    public async Task A_missing_server_certificate_is_noted_until_it_is_fixed()
    {
        using var device = new Device();
        using var server = new Silent();
        var store = new LinuxCredentialStore(device.Paths.Config);
        var credential = new StoredCredential(
            "refresh", Guid.NewGuid(), [server.Url.ToString()], new string('0', 64), device.Environment.MachineId, DateTimeOffset.UtcNow);
        await store.SaveAsync(credential, Ct);
        await using var agent = await Running.StartAsync(device);

        await UntilNoteAsync(agent.State, "caCertificate");
        await store.SaveAsync(credential with { CaCertificateSha256 = null }, Ct);
        await UntilNoteAsync(agent.State, "caCertificate", present: false);
    }

    [Fact]
    public async Task A_command_poll_that_changes_nothing_does_not_wake_the_scheduler()
    {
        using var device = new Device();
        await using var server = await Server.StartAsync(fixture, device);
        var watched = new Watched(new LinuxCredentialStore(device.Paths.Config));
        await using var agent = await Running.StartAsync(device, device.Agent(
            replace: s => s with { Credentials = watched },
            tune: o => o with { CommandPollInterval = TimeSpan.FromMilliseconds(50) }));
        await UntilAsync(() => server.Front.Count("GET", "/api/backup/device/jobs") >= 1, "the first poll");
        await Task.Delay(TimeSpan.FromSeconds(1));
        var loads = watched.Loads;

        // Nothing should happen here: there is no event to wait for. The credential is read once in each pass of the scheduler.
        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.InRange(watched.Loads - loads, 0, 1);
    }

    [Fact]
    public async Task An_unexpected_failure_is_retried()
    {
        using var device = new Device();
        var watched = new Watched(new LinuxCredentialStore(device.Paths.Config)) { FailOnce = true };
        await using var agent = await Running.StartAsync(device, device.Agent(replace: s => s with { Credentials = watched }, tune: Quick));

        await UntilNoteAsync(agent.State, "relinkRequired");
        Assert.True(device.Logged("Error inesperado"), string.Join('\n', device.Log));
    }

    [Fact]
    public async Task The_priority_of_the_process_is_lowered()
    {
        using var device = new Device();
        var environment = new FakeProcessEnvironment { Paths = device.Paths, MachineId = "m" };
        await using var agent = await Running.StartAsync(device, device.Agent(environment, tune: Quick));

        await UntilAsync(() => environment.LowPriority, "the low priority");
    }

    [Fact]
    public async Task Two_users_run_their_agents_side_by_side_each_with_its_own_state()
    {
        using var one = new Device();
        using var other = new Device();
        await using var first = await Running.StartAsync(one);
        await using var second = await Running.StartAsync(other);

        await UntilNoteAsync(first.State, "relinkRequired");
        await UntilNoteAsync(second.State, "relinkRequired");
        Assert.NotEqual(one.Paths.State.Value, other.Paths.State.Value);
    }

    [RootFact]
    public async Task A_credential_folder_of_another_owner_refuses_to_start()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        using (var chown = Process.Start("chown", ["-R", "65534", device.Paths.Config.Value]))
            await chown.WaitForExitAsync();

        var exit = await device.Agent().RunAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackgroundExit.Refused, exit);
    }

    [Fact]
    public async Task Sigterm_in_the_middle_of_an_upload_resumes_later_without_sending_again()
    {
        using var device = new Device();
        AddFiles(device, 5);
        await using var server = await Server.StartAsync(fixture, device);
        server.Front.HoldUploads();
        using (var process = AgentProcess.Start(device))
        {
            // A poll of the jobs means that the state is ready.
            await UntilAsync(() => server.Front.Count("GET", "/api/backup/device/jobs", 200) >= 1, "the first poll");
            await using (var state = await device.ClientStateAsync())
                await AddRunNowAsync(state, "Fotos");
            await UntilAsync(() => server.Front.Held > 0, "an upload in progress");
            var terminated = process.TerminateAsync();
            await UntilAsync(() => process.Output.Contains("shutting down", StringComparison.OrdinalIgnoreCase), "the stop to begin");
            server.Front.Release();
            await terminated;
            Assert.True(process.ExitCode == 0, process.Output);
        }

        await using var agent = await Running.StartAsync(device);
        await UntilAsync(() => server.Front.Count("POST", "/complete", 200) == 1, "the run");

        // Six files: one creation and one transfer each, over both lives of the agent.
        Assert.Equal(6, server.Front.Count("POST", "/uploads"));
        Assert.Equal(6, server.Front.Count("PATCH", null));
    }

    private sealed class Watched(ICredentialStore inner) : ICredentialStore
    {
        private int _loads;

        public bool FailOnce;

        public int Loads => Volatile.Read(ref _loads);

        public Task<StoredCredential?> LoadAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _loads);
            if (!FailOnce)
                return inner.LoadAsync(ct);
            FailOnce = false;
            throw new InvalidDataException("injected");
        }

        public Task SaveAsync(StoredCredential credential, CancellationToken ct) => inner.SaveAsync(credential, ct);

        public Task DeleteAsync(CancellationToken ct) => inner.DeleteAsync(ct);

        public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) => inner.CheckAsync(ct);
    }

    private sealed class AgentProcess : IDisposable
    {
        private readonly Process _process = new();
        private readonly List<string> _output = [];

        public bool HasExited => _process.HasExited;

        public int ExitCode => _process.ExitCode;

        public int Id => _process.Id;

        public string Output
        {
            get
            {
                lock (_output)
                    return string.Join('\n', _output);
            }
        }

        public static AgentProcess Start(Device device)
        {
            var agent = new AgentProcess();
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in (string[])[AgentDll(), "run", "--background", "--allow-privileged"])
                start.ArgumentList.Add(argument);
            foreach (var (key, value) in device.Variables)
                start.Environment[key] = value;
            agent._process.StartInfo = start;
            void Keep(object _, DataReceivedEventArgs e)
            {
                lock (agent._output)
                    agent._output.Add(e.Data ?? "");
            }

            agent._process.OutputDataReceived += Keep;
            agent._process.ErrorDataReceived += Keep;
            agent._process.Start();
            agent._process.BeginOutputReadLine();
            agent._process.BeginErrorReadLine();
            return agent;
        }

        public async Task TerminateAsync()
        {
            using (var kill = Process.Start("kill", ["-TERM", Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
                await kill.WaitForExitAsync();
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
        }

        public void Dispose()
        {
            if (!_process.HasExited)
                _process.Kill();
            _process.Dispose();
        }
    }

    /// <summary>The real server, with a user, a linked device and one Job over its photos.</summary>
    private sealed class Server : IAsyncDisposable
    {
        private OidcTestHost _host = null!;

        public FaultyFront Front { get; private set; } = null!;

        public Guid JobId { get; private set; }

        public string RefreshToken { get; private set; } = "";

        public static async Task<Server> StartAsync(IdentityDatabaseFixture fixture, Device device)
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
            var server = new Server { _host = host, Front = await FaultyFront.StartAsync(host) };
            await SeedUserAsync(host, "root", IdentityRole.Superadmin);
            var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
            await using (var scope = host.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);
            var pwa = await LoginAsync(host, "lucia");
            var root = await LoginAsync(host, "root");
            var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
            var sink = new Sink();
            using var channel = new DeviceCloudChannel(
                new DeviceCloudClientOptions([server.Front.Url], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null), sink);
            var linked = await channel.Session.LinkAsync(
                server.Front.Url, (await JsonAsync(code)).GetProperty("code").GetString()!, "Portátil", "linux", Ct);
            var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Docs", ownerUserId = lucia }, root);
            var job = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = linked.DeviceId, name = "Fotos", targetFolderId = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid(),
                sources = new[] { new { name = "Fotos", clientPath = device.Source } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "propagate",
            }, pwa);
            Assert.Equal(HttpStatusCode.Created, job.StatusCode);
            server.JobId = (await JsonAsync(job)).GetProperty("id").GetGuid();
            server.RefreshToken = sink.Stored!.RefreshToken;
            await device.SaveCredentialAsync(server.Front.Url, server.RefreshToken, sink.Stored!.DeviceId);
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            Front.Release();
            await Front.DisposeAsync();
            await _host.DisposeAsync();
            await _host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    /// <summary>A loopback socket in front of the in-process server, where faults are injected.</summary>
    private sealed class FaultyFront(WebApplication app, HttpClient inner) : IAsyncDisposable
    {
        private readonly List<(string Method, string Path, int Status)> _requests = [];
        private TaskCompletionSource? _hold;
        private int _held;
        private (string Suffix, int Times) _fail = ("", 0);
        private string? _unavailable;
        private string? _reject;
        private Action<JsonArray>? _jobs;

        public Uri Url => new(app.Urls.First());

        public int Held => Volatile.Read(ref _held);

        public void HoldUploads() => _hold = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => Interlocked.Exchange(ref _hold, null)?.TrySetResult();

        /// <summary>With a status that the client does not retry by itself, so that the retry under test is that of the agent.</summary>
        public void Fail(string suffix, int times) => _fail = (suffix, times);

        public void Unavailable(string method, string path) => _unavailable = $"{method} {path}";

        public void Reject(string code) => _reject = code;

        public void RewriteJobs(Action<JsonArray> rewrite) => _jobs = rewrite;

        /// <summary>Requests received, by method, end of the path and answer; an upload creation ends in "/uploads".</summary>
        public int Count(string method, string? suffix, int? status = null)
        {
            lock (_requests)
                return _requests.Count(r => r.Method == method && (suffix is null || r.Path.EndsWith(suffix, StringComparison.Ordinal))
                    && (status is null || r.Status == status));
        }

        public static async Task<FaultyFront> StartAsync(OidcTestHost host)
        {
            var inner = new HttpClient(host.Factory.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost") };
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var front = new FaultyFront(app, inner);
            app.Run(front.HandleAsync);
            await app.StartAsync();
            return front;
        }

        private async Task HandleAsync(HttpContext context)
        {
            var method = context.Request.Method;
            var path = context.Request.Path.Value!;
            var index = 0;
            lock (_requests)
            {
                index = _requests.Count;
                _requests.Add((method, path, 0));
            }

            await ForwardAsync(context, method, path);
            lock (_requests)
                _requests[index] = (method, path, context.Response.StatusCode);
        }

        private async Task ForwardAsync(HttpContext context, string method, string path)
        {
            var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            var jobs = method == "GET" && path == "/api/backup/device/jobs" ? _jobs : null;
            if (method == "PATCH" && _hold is { } hold)
            {
                Interlocked.Increment(ref _held);
                await hold.Task.WaitAsync(context.RequestAborted);
            }

            if (_fail.Times > 0 && path.EndsWith(_fail.Suffix, StringComparison.Ordinal))
            {
                _fail.Times--;
                context.Response.StatusCode = 500;
                return;
            }

            if (_unavailable == $"{method} {path}")
            {
                context.Response.StatusCode = 400;
                return;
            }

            if (_reject is { } code && method == "POST" && path == "/api/backup/runs")
            {
                context.Response.StatusCode = 403;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsync($$"""{"title":"Rejected","status":403,"code":"{{code}}"}""");
                return;
            }

            using var request = new HttpRequestMessage(new HttpMethod(method), path + context.Request.QueryString.ToString());
            if (body.Length > 0 || context.Request.ContentType is not null)
                request.Content = new ByteArrayContent(body.ToArray());
            foreach (var (name, values) in context.Request.Headers)
            {
                if (name is "Host" or "Content-Length" or "Connection" or "Transfer-Encoding" || (jobs is not null && name == "If-None-Match"))
                    continue;
                if (!request.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
                    request.Content?.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
            }

            using var response = await inner.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
            {
                if (name is not ("Transfer-Encoding" or "Connection") && !(jobs is not null && name is "ETag" or "Content-Length"))
                    context.Response.Headers[name] = values.ToArray();
            }

            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotModified)
                return;
            if (jobs is null)
            {
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
                return;
            }

            var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(context.RequestAborted))!;
            jobs(document["jobs"]!.AsArray());
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(document.ToJsonString()), context.RequestAborted);
        }

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            inner.Dispose();
        }
    }
}
