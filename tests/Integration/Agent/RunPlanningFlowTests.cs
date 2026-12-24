using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issues 0198 and 0199, integration layer: whole runs against the server in process, with a real state database.</summary>
public sealed partial class RunPlanningFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Folder = "/mnt/disk/docs";
    private static readonly Uri Server = new("https://localhost");
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class Sink : ICredentialSink
    {
        private DeviceCredential? _stored;
        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(_stored);
        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct) { _stored = credential; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken ct) { _stored = null; return Task.CompletedTask; }
    }

    /// <summary>Simulated time: a wait moves the clock to the end of it and fires at once.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly Lock _gate = new();
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
                return _now;
        }

        public override long GetTimestamp() => GetUtcNow().UtcTicks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
                return System.CreateTimer(callback, state, dueTime, period);
            lock (_gate)
                _now += dueTime;
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }

    /// <summary>Records the calls; can drop the response of a batch, let the process die before it, or act before a PATCH.</summary>
    private sealed class Proxy(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public readonly List<string> Batches = [];
        public int? DropResponseOf;
        public int? DieAt;

        public Func<int, CancellationToken, Task>? BeforePatch;
        public Func<Task>? BeforeClose;
        public Func<string, Task>? BeforeBatch;
        public int Patches;
        public int PeakPatches;
        public int Replans;
        private int _inFlight;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Patch)
            {
                var patch = Interlocked.Increment(ref Patches);
                var now = Interlocked.Increment(ref _inFlight);
                lock (Batches)
                    PeakPatches = Math.Max(PeakPatches, now);
                try
                {
                    if (BeforePatch is not null)
                        await BeforePatch(patch, cancellationToken);
                    return await base.SendAsync(request, cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }

            if (path.EndsWith("/plan/close", StringComparison.Ordinal) && BeforeClose is { } closing)
                await closing();
            if (path.EndsWith("/replans", StringComparison.Ordinal))
                Interlocked.Increment(ref Replans);
            if (!path.EndsWith("/manifest", StringComparison.Ordinal) || request.Method != HttpMethod.Post)
                return await base.SendAsync(request, cancellationToken);

            if (BeforeBatch is { } batch)
                await batch(request.RequestUri!.Segments[^2].TrimEnd('/'));

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var number = Batches.Count + 1;
            if (DieAt == number)
                throw new InvalidOperationException("The process dies here.");
            Batches.Add(body);
            var response = await base.SendAsync(request, cancellationToken);
            if (DropResponseOf == number)
            {
                DropResponseOf = null;
                throw new HttpRequestException("Response lost.");
            }

            return response;
        }
    }

    private sealed partial class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Proxy Proxy { get; init; }
        public required DeviceCloudChannel Channel { get; init; }
        public required string Pwa { get; init; }
        public required string Lucia { get; init; }

        /// <summary>Who owns the shared folder that is the destination, when it is not lucia's own.</summary>
        public string? Pablo { get; init; }
        public readonly InMemoryFileSystem Files = new();
        public readonly string StateFolder = Directory.CreateTempSubdirectory("run-flow-").FullName;

        public BackupProtocolClient Backup => new(Channel);

        /// <summary>The definition the Job was created with, with another interval.</summary>
        public required Func<int, object> JobDefinition { get; init; }

        /// <summary>Lucía edits the Job in the PWA: it gets revision 2.</summary>
        public async Task ReviseJobAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{(await JobAsync()).Id}")
            {
                Content = System.Net.Http.Json.JsonContent.Create(JobDefinition(120)),
            };
            request.Headers.Authorization = new("Bearer", Pwa);
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            var response = await Host.SecureClient().SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Channel.Dispose();
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            Directory.Delete(StateFolder, recursive: true);
        }

        public async Task<(PlanningResult Result, AgentJob Job)> RunAsync(RunOptions? options = null, int? planMax = null, AgentJob? job = null)
        {
            job ??= await JobAsync();
            var limits = (await Backup.GetProtocolAsync(Ct)).Limits with { BatchMaxEntries = 2 };
            limits = limits with { PlanMaxEntries = planMax ?? limits.PlanMaxEntries };
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(StateFolder), null);
            var coordinator = new RunCoordinator(Backup, state, Files, new FakeProcessEnvironment(), TimeProvider.System, options);
            return (await coordinator.RunAsync(job, limits, RunTrigger.Manual, Ct), job);
        }

        /// <summary>The whole entry of the engine: plans or resumes, uploads and completes.</summary>
        public async Task<RunOutcome> ExecuteAsync(
            TimeProvider? time = null, IDeviceConditions? conditions = null, int parallel = 4, long? limit = null, CancellationToken ct = default,
            RunOptions? options = null, CancellationToken stop = default,
            int? planMax = null)
        {
            var job = await JobAsync();
            var limits = (await Backup.GetProtocolAsync(Ct)).Limits with { MaxConcurrentUploads = parallel };
            limits = limits with { PlanMaxEntries = planMax ?? limits.PlanMaxEntries };
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(StateFolder), null);
            await state.SetConfigAsync(
                new Dictionary<string, string?> { [AgentConfigKeys.UploadBandwidthLimitBytesPerSecond] = limit?.ToString(CultureInfo.InvariantCulture) }, Ct);
            var executor = new RunExecutor(Backup, new TusUploader(Channel), state, Files, new FakeProcessEnvironment(),
                conditions ?? new FakeDeviceConditions(), new BandwidthLimiter(null, time), time ?? TimeProvider.System, options);
            return await executor.RunAsync(job, limits, RunTrigger.Manual, ct, stop);
        }

        public async Task<AgentJob> JobAsync() => Assert.Single((await Backup.GetJobsAsync(null, Ct)).Value!.Jobs);

        public async Task<IReadOnlyList<IndexEntry>> IndexAsync()
        {
            var job = await JobAsync();
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(StateFolder), null);
            return await state.GetIndexEntriesAsync(job.Id, "Docs", Ct);
        }

        public async Task<LocalRun> LocalRunAsync(RunOutcome outcome)
        {
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(StateFolder), null);
            return (await state.GetRunAsync(outcome.LocalRunId!.Value, Ct))!;
        }

        /// <summary>The files of the source in the destination, by name.</summary>
        public async Task<IReadOnlyDictionary<string, Guid>> DocsAsync() =>
            (await ChildrenAsync((await JobAsync()).DeviceRootNodeId)).TryGetValue("Docs", out var docs)
                ? await ChildrenAsync(docs)
                : new Dictionary<string, Guid>();

        public void Write(string name, string content) => Files.WriteFile(new LocalPath($"{Folder}/{name}"), Encoding.UTF8.GetBytes(content));

        public async Task<IReadOnlyDictionary<string, Guid>> ChildrenAsync(Guid node)
        {
            var response = await SendAsync(Host, HttpMethod.Get, $"/api/nodes/{node}/children?limit=100", null, Pwa);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonAsync(response)).GetProperty("items").EnumerateArray()
                .ToDictionary(n => n.GetProperty("name").GetString()!, n => n.GetProperty("id").GetGuid());
        }
    }

    private async Task<World> StartAsync(string[]? otherSources = null, bool shared = false, int files = 5, int? size = null)
    {
        var database = $"runflow_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);

        var pwa = await LoginAsync(host, "lucia");
        var admin2 = await LoginAsync(host, "root");
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
        var proxy = new Proxy(host.Factory.Server.CreateHandler());
        var channel = new DeviceCloudChannel(new DeviceCloudClientOptions([Server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null),
            new Sink(), null, null, proxy, null);
        var linked = await channel.Session.LinkAsync(Server, (await JsonAsync(code)).GetProperty("code").GetString()!, "Portátil", "linux", Ct);
        var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Docs", ownerUserId = lucia }, admin2);
        Assert.Equal(HttpStatusCode.Created, space.StatusCode);
        var target = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid();
        string? pabloPwa = null;
        if (shared)
        {
            var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
            pabloPwa = await LoginAsync(host, "pablo");
            var other = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Pablo", ownerUserId = pablo }, admin2);
            var folder = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{(await JsonAsync(other)).GetProperty("rootNodeId").GetGuid()}/folders",
                new { name = "Compartida" }, pabloPwa);
            target = (await JsonAsync(folder)).GetProperty("id").GetGuid();
            var grant = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{target}/acl/entries/user/{lucia}",
                new { allow = new[] { "read", "write", "backup.manage" } }, pabloPwa);
            Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());
        }

        object Definition(int interval) => new
        {
            deviceId = linked.DeviceId, name = "Docs", targetFolderId = target,
            sources = new[] { new { name = "Docs", clientPath = Folder } }
                .Concat((otherSources ?? []).Select(n => new { name = n, clientPath = $"/mnt/disk/{n}" })).ToArray(),
            schedule = new { kind = "interval", intervalMinutes = interval, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "propagate",
        };

        var job = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", Definition(60), pwa);
        Assert.Equal(HttpStatusCode.Created, job.StatusCode);

        var world = new World { JobDefinition = Definition, Host = host, Proxy = proxy, Channel = channel, Pwa = pwa, Lucia = lucia.ToString(), Pablo = pabloPwa };
        world.Files.AddDirectory(new LocalPath(Folder));
        for (var i = 0; i < files; i++)
        {
            var content = Encoding.UTF8.GetBytes($"content {i}");
            if (size is { } bytes)
                Array.Resize(ref content, bytes);
            world.Files.WriteFile(new LocalPath($"{Folder}/f{i}.txt"), content);
        }

        return world;
    }

    [Fact]
    public async Task An_orderly_stop_finishes_the_current_patch_keeps_the_location_and_sends_no_more()
    {
        await using var w = await StartAsync(files: 1, size: 3 * 1024 * 1024);
        using var stop = new CancellationTokenSource();
        w.Proxy.BeforePatch = async (_, _) => await stop.CancelAsync();
        var options = new RunOptions { UploadChunkMaxBytes = 1024 * 1024 };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.ExecuteAsync(options: options, stop: stop.Token));

        Assert.Equal(1, w.Proxy.Patches);
        w.Proxy.BeforePatch = null;
        var outcome = await w.ExecuteAsync(options: options);
        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(3, w.Proxy.Patches);
    }

    [Fact]
    public async Task A_lost_batch_response_is_answered_again_and_the_plan_closes()
    {
        await using var w = await StartAsync();
        w.Proxy.DropResponseOf = 2;

        var (result, _) = await w.RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(4, w.Proxy.Batches.Count);
        Assert.Equal(w.Proxy.Batches[1], w.Proxy.Batches[2]);
    }

    [Fact]
    public async Task After_dying_between_batches_only_the_missing_one_is_sent()
    {
        await using var w = await StartAsync();
        w.Proxy.DieAt = 3;
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.RunAsync());
        w.Proxy.DieAt = null;

        var (result, _) = await w.RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(3, w.Proxy.Batches.Count);
    }

    // Escenario: reconciliacion semanal repara un borrado hecho en la PWA (U4)
    [Fact]
    public async Task The_reconciliation_brings_back_a_file_trashed_on_the_server()
    {
        await using var w = await StartAsync();
        var (_, job) = await w.RunAsync();
        Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync()).Status);
        var docs = (await w.ChildrenAsync(job.DeviceRootNodeId))["Docs"];
        var trashed = await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{(await w.ChildrenAsync(docs))["f0.txt"]}", null, w.Pwa);
        Assert.True(trashed.IsSuccessStatusCode);
        Assert.DoesNotContain("f0.txt", (await w.ChildrenAsync(docs)).Keys);

        var (result, _) = await w.RunAsync(new RunOptions { FullVerifyInterval = TimeSpan.Zero });

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Contains("f0.txt", (await w.ChildrenAsync(docs)).Keys);
        // The file comes back by a link, which is confirmed by the report of the run.
        Assert.Equal(IndexEntryState.Pending, (await w.IndexAsync()).Single(e => e.RelativePath == "f0.txt").State);
        Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync()).Status);
        Assert.All(await w.IndexAsync(), e => Assert.Equal(IndexEntryState.Confirmed, e.State));
    }

    [Fact]
    public async Task A_full_copy_is_uploaded_and_completed_and_a_deletion_leaves_the_index()
    {
        await using var w = await StartAsync();

        var first = await w.ExecuteAsync();

        Assert.Equal(RunStatus.Completed, first.Status);
        Assert.Equal(RunState.Completed, first.Report!.State);
        Assert.Equal(5, (await w.DocsAsync()).Count);
        Assert.All(await w.IndexAsync(), e => Assert.Equal(IndexEntryState.Confirmed, e.State));
        Assert.Equal(5, (await w.IndexAsync()).Count);
        Assert.Equal(LocalRunPhase.Done, (await w.LocalRunAsync(first)).Phase);

        w.Files.Remove(new LocalPath($"{Folder}/f0.txt"));
        var second = await w.ExecuteAsync();

        Assert.Equal(RunStatus.Completed, second.Status);
        Assert.DoesNotContain("f0.txt", (await w.DocsAsync()).Keys);
        Assert.Equal(["f1.txt", "f2.txt", "f3.txt", "f4.txt"], (await w.IndexAsync()).Select(e => e.RelativePath).Order());
    }

    [Fact]
    public async Task A_run_cut_while_uploading_goes_on_and_sends_only_what_is_missing()
    {
        await using var w = await StartAsync();
        using var cut = new CancellationTokenSource();
        w.Proxy.BeforePatch = (patch, ct) =>
        {
            if (patch != 3)
                return Task.CompletedTask;
            cut.Cancel();
            return Task.FromException(new OperationCanceledException(cut.Token));
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.ExecuteAsync(parallel: 1, ct: cut.Token));
        w.Proxy.BeforePatch = null;
        w.Proxy.Patches = 0;

        var outcome = await w.ExecuteAsync(parallel: 1);

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(3, w.Proxy.Patches);
        Assert.Equal(5, (await w.DocsAsync()).Count);
        Assert.Equal(5, (await w.IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }

    // Escenario: fichero que cambia durante la subida
    [Fact]
    public async Task A_file_changed_after_its_hash_gets_a_hash_mismatch_and_is_replanned()
    {
        await using var w = await StartAsync();
        var (planned, _) = await w.RunAsync();
        Assert.Equal(PlanningStatus.ReadyToUpload, planned.Status);
        w.Write("f0.txt", "a different content");

        var outcome = await w.ExecuteAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(1, w.Proxy.Replans);
        Assert.Equal(RunState.Completed, outcome.Report!.State);
        var entry = (await w.IndexAsync()).Single(e => e.RelativePath == "f0.txt");
        Assert.Equal(IndexEntryState.Confirmed, entry.State);
        Assert.Equal(19, entry.Size);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("a different content"))), entry.Sha256);
    }

    // Escenario: completar con incidencias
    [Fact]
    public async Task A_locked_file_and_a_missing_source_complete_with_errors()
    {
        await using var w = await StartAsync(otherSources: ["Gone"]);
        await w.RunAsync();
        using var locked = w.Files.Lock(new LocalPath($"{Folder}/f0.txt"));

        var outcome = await w.ExecuteAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(RunState.CompletedWithErrors, outcome.Report!.State);
        Assert.Contains(outcome.Report.Issues, i => i.Code == ClientIssueCodes.FileLocked);
        Assert.Contains(outcome.Report.Issues, i => i.Code == ClientIssueCodes.SourceNotFound);
        Assert.Equal(4, (await w.DocsAsync()).Count);
        Assert.DoesNotContain(await w.IndexAsync(), e => e.RelativePath == "f0.txt" && e.State == IndexEntryState.Confirmed);
    }

    // Escenario: error, la Ejecucion se cancelo en la PWA
    [Fact]
    public async Task A_run_cancelled_in_the_PWA_while_uploading_is_closed_as_cancelled()
    {
        await using var w = await StartAsync();
        await w.RunAsync();
        Guid serverRun;
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(w.StateFolder), null))
            serverRun = Assert.Single(await state.GetUnfinishedRunsAsync(Ct)).ServerRunId!.Value;
        w.Proxy.BeforePatch = async (patch, _) =>
        {
            if (patch != 1)
                return;
            var cancelled = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{serverRun}/cancel", null, w.Pwa);
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        };

        var outcome = await w.ExecuteAsync(parallel: 1);

        Assert.Equal(RunStatus.RunEnded, outcome.Status);
        Assert.Equal(LocalRunPhase.Cancelled, (await w.LocalRunAsync(outcome)).Phase);
        Assert.Equal(1, w.Proxy.Patches);
        Assert.Empty(await w.DocsAsync());
    }

    // Escenario: permiso denegado al escribir un fichero protegido
    [Fact]
    public async Task A_deny_write_on_the_existing_File_leaves_the_index_and_the_rest_goes_on()
    {
        await using var w = await StartAsync(shared: true, files: 2);
        Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync()).Status);
        var before = (await w.IndexAsync()).Single(e => e.RelativePath == "f0.txt");
        w.Write("f0.txt", "protected, changed");
        w.Write("f1.txt", "free, changed");
        await w.RunAsync();
        var file = (await w.DocsAsync())["f0.txt"];
        var deny = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{file}/acl/entries/user/{w.Lucia}",
            new { allow = Array.Empty<string>(), deny = new[] { "write" } }, w.Pablo!);
        Assert.True(deny.IsSuccessStatusCode, await deny.Content.ReadAsStringAsync());

        var outcome = await w.ExecuteAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(RunState.CompletedWithErrors, outcome.Report!.State);
        Assert.Contains(outcome.Report.Issues, i => i.Code == "denied");
        var index = await w.IndexAsync();
        Assert.Equal(before.Sha256, index.Single(e => e.RelativePath == "f0.txt").Sha256);
        Assert.Equal(13, index.Single(e => e.RelativePath == "f1.txt").Size);
    }

    [Fact]
    public async Task A_large_run_cancelled_on_the_server_before_closing_copies_everything_the_next_time()
    {
        await using var w = await StartAsync();
        w.Proxy.BeforeBatch = async run =>
        {
            w.Proxy.BeforeBatch = null;
            var cancel = await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", new { }, w.Pwa);
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        };

        var (result, job) = await w.RunAsync(planMax: 3);

        Assert.Equal(PlanningStatus.RunEnded, result.Status);
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(w.StateFolder), null))
            Assert.Empty(await state.GetPendingPlanAsync(job.Id, Ct));
        for (var i = 0; i < 2; i++)
            Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync(planMax: 3)).Status);
        Assert.Equal(5, (await w.DocsAsync()).Count);
    }

    [Fact]
    public async Task No_run_sends_more_deletions_than_a_plan_holds()
    {
        await using var w = await StartAsync();
        Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync()).Status);
        for (var i = 0; i < 4; i++)
            w.Files.Remove(new LocalPath($"{Folder}/f{i}.txt"));
        w.Write("new.txt", "new");
        w.Proxy.Batches.Clear();

        for (var i = 0; i < 3; i++)
            Assert.Equal(RunStatus.Completed, (await w.ExecuteAsync(planMax: 3)).Status);

        var deletions = w.Proxy.Batches.Select(b => System.Text.Json.JsonDocument.Parse(b).RootElement.GetProperty("deletions").GetArrayLength()).ToList();
        Assert.All(deletions, n => Assert.InRange(n, 0, 3));
        Assert.Equal(4, deletions.Sum());
        Assert.Equal(["f4.txt", "new.txt"], (await w.DocsAsync()).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_run_left_open_with_an_older_revision_of_the_job_is_cancelled_and_another_one_opened()
    {
        await using var w = await StartAsync();
        var job = await w.JobAsync();
        var old = await w.Backup.OpenRunAsync(new OpenRunRequest(job.Id, RunTrigger.Manual), Ct);
        await w.ReviseJobAsync();

        var (result, _) = await w.RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(RunState.Cancelled, (await w.Backup.GetRunAsync(old.Id, Ct)).State);
    }

    [Fact]
    public async Task With_the_job_it_had_before_an_edit_the_agent_plans_nothing()
    {
        await using var w = await StartAsync();
        var old = await w.JobAsync();
        await w.ReviseJobAsync();

        await Assert.ThrowsAsync<JobOutdatedException>(() => w.RunAsync(job: old));

        Assert.Empty(w.Proxy.Batches);
    }

    // Escenario: subidas en paralelo con limite de ancho de banda
    [Fact]
    public async Task Ten_files_go_four_at_a_time_and_no_faster_than_the_limit()
    {
        const int Size = 8 * 1024 * 1024;
        await using var w = await StartAsync(files: 10, size: Size);
        await w.RunAsync();
        var four = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Proxy.BeforePatch = async (patch, ct) =>
        {
            if (patch == 4)
                four.TrySetResult();
            await four.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        };
        var time = new Clock();
        var start = time.GetUtcNow();

        var outcome = await w.ExecuteAsync(time, limit: 4 * 1024 * 1024);

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(4, w.Proxy.PeakPatches);
        // 80 MiB at 4 MiB/s, less the second of burst the limiter starts with.
        Assert.True(time.GetUtcNow() - start >= TimeSpan.FromSeconds(19), $"Sent in {time.GetUtcNow() - start}.");
        Assert.Equal(10, (await w.IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }
}
