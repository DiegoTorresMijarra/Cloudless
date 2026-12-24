using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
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
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0199: uploading and completing a run, with a scripted server and a scripted uploader.</summary>
public sealed class RunExecutorTests : IAsyncLifetime
{
    private const string Folder = "/mnt/disk/docs";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid JobId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly string _stateFolder = Directory.CreateTempSubdirectory("run-executor-").FullName;
    private readonly InMemoryFileSystem _files = new();
    private readonly Clock _time = new();
    private readonly Server _server = new();
    private readonly Uploader _tus;
    private readonly Conditions _conditions = new();
    private SqliteAgentStateStore _state = null!;

    public RunExecutorTests() => _tus = new Uploader(_server);

    public async Task InitializeAsync()
    {
        _files.AddDirectory(new LocalPath(Folder));
        _state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(_stateFolder), null);
    }

    public async Task DisposeAsync()
    {
        await _state.DisposeAsync();
        Directory.Delete(_stateFolder, recursive: true);
    }

    [Fact]
    public async Task Everything_is_uploaded_confirmed_and_completed()
    {
        Write("a.txt", "alpha");
        Write("b.txt", "beta");

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Single(_server.Completes);
        var index = await IndexAsync();
        Assert.Equal(2, index.Count(e => e.State == IndexEntryState.Confirmed && e.LastResult == "created"));
        Assert.Equal(Hash("alpha"), index.Single(e => e.RelativePath == "a.txt").Sha256);
        Assert.Equal(5, index.Single(e => e.RelativePath == "a.txt").Size);
        Assert.NotNull(index.Single(e => e.RelativePath == "a.txt").FileIdentity);
        var run = (await _state.GetRunAsync(outcome.LocalRunId!.Value, Ct))!;
        Assert.Equal(LocalRunPhase.Done, run.Phase);
        Assert.Equal(_time.GetUtcNow(), run.FinishedAt);
    }

    [Fact]
    public async Task No_more_than_four_uploads_are_in_flight()
    {
        for (var i = 0; i < 10; i++)
            Write($"f{i}.txt", $"content {i}");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = 0;
        var peak = 0;
        _tus.Before = async _ =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref peak, now);
            if (now == 4)
                release.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Yield();
            Interlocked.Decrement(ref inFlight);
        };

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(4, peak);
        Assert.Equal(10, (await IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }

    [Fact]
    public async Task A_charging_only_job_stops_sending_on_battery_and_goes_on_when_plugged()
    {
        Write("a.txt", "alpha");
        var checksAtResume = 0;
        _tus.DuringUpload = async (limiter, ct) =>
        {
            await limiter.WaitAsync(1, ct);
            _conditions.UnpluggedFor = 3;
            var before = _conditions.Checks;
            _time.Advance(TimeSpan.FromSeconds(61));
            await limiter.WaitAsync(1, ct);
            checksAtResume = _conditions.Checks - before;
        };

        var outcome = await RunAsync(chargingOnly: true, trigger: RunTrigger.Scheduled);

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(4, checksAtResume);
        Assert.Equal(1, _server.Opened);
    }

    [Fact]
    public async Task A_manual_run_is_not_paused()
    {
        Write("a.txt", "alpha");
        _conditions.UnpluggedFor = int.MaxValue;

        var outcome = await RunAsync(chargingOnly: true, trigger: RunTrigger.Manual);

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(0, _conditions.Checks);
    }

    [Fact]
    public async Task A_file_changed_before_its_upload_is_replanned_and_confirmed_with_what_was_sent()
    {
        Write("a.txt", "alpha");
        _tus.Before = request =>
        {
            if (_tus.Requests.Count == 1)
                Write("a.txt", "ALPHA, longer now");
            return Task.CompletedTask;
        };

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(2, _tus.Requests.Count);
        Assert.NotEqual(_tus.Requests[0].UploadId, _tus.Requests[1].UploadId);
        var entry = Assert.Single(await IndexAsync());
        Assert.Equal(IndexEntryState.Confirmed, entry.State);
        Assert.Equal(Hash("ALPHA, longer now"), entry.Sha256);
        Assert.Equal(17, entry.Size);
    }

    [Fact]
    public async Task A_file_that_keeps_changing_is_left_for_the_next_run()
    {
        Write("a.txt", "v0");
        _tus.Before = _ =>
        {
            Write("a.txt", $"v{_tus.Requests.Count}");
            return Task.CompletedTask;
        };

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(3, _tus.Requests.Count);
        Assert.DoesNotContain(await IndexAsync(), e => e.State == IndexEntryState.Confirmed);
        Assert.Single(_server.Completes);
    }

    [Fact]
    public async Task A_locked_and_a_deleted_file_go_as_client_issues_and_the_rest_is_uploaded()
    {
        Write("a.txt", "alpha");
        Write("gone.txt", "gone");
        Write("locked.txt", "locked");
        IDisposable? held = null;
        _server.OnClose = () =>
        {
            held = _files.Lock(new LocalPath($"{Folder}/locked.txt"));
            _files.Remove(new LocalPath($"{Folder}/gone.txt"));
        };

        var outcome = await RunAsync();
        held?.Dispose();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        var issues = Assert.Single(_server.Completes).ClientIssues.OrderBy(i => i.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(
            [("gone.txt", ClientIssueCodes.Unreadable), ("locked.txt", ClientIssueCodes.FileLocked)],
            issues.Select(i => (i.Path, i.Code)));
        Assert.Equal("a.txt", Assert.Single(await IndexAsync(), e => e.State == IndexEntryState.Confirmed).RelativePath);
    }

    [Fact]
    public async Task A_parent_folder_turned_into_a_link_is_never_followed()
    {
        _files.AddDirectory(new LocalPath($"{Folder}/sub"));
        Write("sub/a.txt", "inside");
        _files.AddDirectory(new LocalPath("/mnt/disk/other"));
        _files.WriteFile(new LocalPath("/mnt/disk/other/a.txt"), "inside"u8.ToArray());
        _server.OnClose = () =>
        {
            _files.Remove(new LocalPath($"{Folder}/sub/a.txt"));
            _files.Remove(new LocalPath($"{Folder}/sub"));
            _files.AddLink(new LocalPath($"{Folder}/sub"), new LocalPath("/mnt/disk/other"));
        };

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(ClientIssueCodes.SymlinkSkipped, Assert.Single(Assert.Single(_server.Completes).ClientIssues).Code);
        Assert.DoesNotContain(await IndexAsync(), e => e.State == IndexEntryState.Confirmed);
    }

    [Fact]
    public async Task A_lost_complete_response_is_asked_again_without_a_new_run()
    {
        Write("a.txt", "alpha");
        _server.LoseCompleteResponse = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync());

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(1, _server.Opened);
        Assert.Equal(2, _server.Completes.Count);
        Assert.Empty(await _state.GetUnfinishedRunsAsync(Ct));
    }

    [Fact]
    public async Task After_a_network_failure_the_next_call_uploads_only_what_is_missing()
    {
        for (var i = 0; i < 6; i++)
            Write($"f{i}.txt", $"content {i}");
        var failed = 0;
        _tus.Before = request => request.NodePath == "Docs/f2.txt" && Interlocked.Increment(ref failed) == 1
            ? throw new HttpRequestException("cut")
            : Task.CompletedTask;

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync());
        Assert.Empty(_server.Completes);
        var done = (await IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed);
        _tus.Requests.Clear();

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal(6 - done, _tus.Requests.Count);
        Assert.Equal(1, _server.Opened);
        Assert.Equal(6, (await IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }

    [Fact]
    public async Task A_run_cancelled_on_the_server_is_closed_as_cancelled_and_not_retried()
    {
        Write("a.txt", "alpha");
        _tus.Before = _ =>
        {
            _server.State = RunState.Cancelled;
            throw new ProtocolException(HttpStatusCode.Conflict, ProtocolErrorCodes.RunNotActive, false, null, null);
        };

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.RunEnded, outcome.Status);
        Assert.Equal(LocalRunPhase.Cancelled, (await _state.GetRunAsync(outcome.LocalRunId!.Value, Ct))!.Phase);
        Assert.Empty(_server.Completes);
        Assert.Empty(_server.Cancels);
    }

    [Fact]
    public async Task A_failure_of_the_agent_itself_cancels_the_run_as_failed()
    {
        Write("a.txt", "alpha");
        _tus.Before = _ => throw new NotSupportedException("bug");

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Failed, outcome.Status);
        Assert.True(Assert.Single(_server.Cancels).Failed);
        Assert.Equal(LocalRunPhase.Failed, (await _state.GetRunAsync(outcome.LocalRunId!.Value, Ct))!.Phase);
    }

    [Fact]
    public async Task A_definitive_rejection_of_one_file_does_not_stop_the_run()
    {
        Write("a.txt", "alpha");
        Write("b.txt", "beta");
        _tus.Before = request => request.NodePath == "Docs/a.txt"
            ? throw new ProtocolException(HttpStatusCode.Forbidden, "node_action_denied", false, null, null)
            : Task.CompletedTask;

        var outcome = await RunAsync();

        Assert.Equal(RunStatus.Completed, outcome.Status);
        Assert.Equal("b.txt", Assert.Single(await IndexAsync()).RelativePath);
        Assert.Single(_server.Completes);
    }

    [Fact]
    public async Task A_server_that_rejects_everything_stops_the_pass_and_spends_no_attempt_of_the_untried()
    {
        for (var i = 0; i < 20; i++)
            Write($"f{i:00}.txt", $"content {i}");
        _tus.Before = _ => throw Unavailable();

        await Assert.ThrowsAsync<ProtocolException>(() => RunAsync(parallel: 1));

        Assert.Equal(3, _tus.Requests.Count);
        var run = Assert.Single(await _state.GetUnfinishedRunsAsync(Ct));
        Assert.Equal(17, (await _state.GetRunEntriesAsync(run.Id, Ct)).Count(e => e.Attempts == 0));

        for (var call = 0; call < 5; call++)
            await Assert.ThrowsAsync<ProtocolException>(() => RunAsync(parallel: 1));
        Assert.DoesNotContain(await _state.GetRunEntriesAsync(run.Id, Ct), e => e.Result == "upload_failed");

        _tus.Before = null;
        Assert.Equal(RunStatus.Completed, (await RunAsync()).Status);
        Assert.Equal(20, (await IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }

    [Fact]
    public async Task Three_broken_files_do_not_keep_the_others_from_being_uploaded()
    {
        for (var i = 0; i < 6; i++)
            Write($"f{i}.txt", $"content {i}");
        _tus.Before = request => request.NodePath is "Docs/f0.txt" or "Docs/f1.txt" or "Docs/f2.txt"
            ? throw Unavailable()
            : Task.CompletedTask;

        await Assert.ThrowsAsync<ProtocolException>(() => RunAsync(parallel: 1));
        Assert.Empty(await IndexAsync());
        await Assert.ThrowsAsync<ProtocolException>(() => RunAsync(parallel: 1));

        Assert.Equal(3, (await IndexAsync()).Count(e => e.State == IndexEntryState.Confirmed));
    }

    private static ProtocolException Unavailable() => new(HttpStatusCode.ServiceUnavailable, null, true, null, null);

    private void Write(string name, string content) =>
        _files.WriteFile(new LocalPath($"{Folder}/{name}"), Encoding.UTF8.GetBytes(content));

    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private Task<IReadOnlyList<IndexEntry>> IndexAsync() => _state.GetIndexEntriesAsync(JobId, "Docs", Ct);

    private Task<RunOutcome> RunAsync(bool chargingOnly = false, RunTrigger trigger = RunTrigger.Manual, int parallel = 4)
    {
        var job = new AgentJob(
            JobId, "Docs", 1, true, Guid.Parse("22222222-2222-2222-2222-222222222222"), DeleteMode.Propagate,
            new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", false, chargingOnly),
            [new AgentJobSource("Docs", Folder, null)], null, false);
        var limits = new ProtocolLimits(1000, 1 << 20, 200_000, 1024, 64, 1 << 30, 1 << 23, parallel, 600, 600, 60, 7, 60, 2);
        var executor = new RunExecutor(
            _server, _tus, _state, _files, new FakeProcessEnvironment(), _conditions, new BandwidthLimiter(null, _time), _time);
        return executor.RunAsync(job, limits, trigger, Ct);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;

        // Elapsed time follows the same clock.
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.UtcTicks;

        // Waits fire at once: the tests count checks, they do not measure time.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
    }

    private sealed class Conditions : IDeviceConditions
    {
        /// <summary>How many of the next power checks answer "on battery".</summary>
        public int UnpluggedFor;

        public int Checks;

        public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => Task.FromResult(ConditionState.Unknown);

        public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct)
        {
            Checks++;
            if (UnpluggedFor <= 0)
                return Task.FromResult(ConditionState.Met);
            UnpluggedFor--;
            return Task.FromResult(ConditionState.NotMet);
        }
    }

    private sealed class Uploader(Server server) : ITusUploader
    {
        public readonly List<TusUploadRequest> Requests = [];
        public Func<TusUploadRequest, Task>? Before;
        public Func<IBandwidthLimiter, CancellationToken, Task>? DuringUpload;

        public async Task<TusUploadOutcome> UploadAsync(
            TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter, IProgress<long>? progress, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add(request);
            if (Before is not null)
                await Before(request);
            if (DuringUpload is not null)
                await DuringUpload(limiter, ct);

            await using var content = await source.OpenAsync(0, ct);
            var sent = new MemoryStream();
            await content.CopyToAsync(sent, ct);
            Assert.Equal(request.Size, sent.Length);
            if (request.Sha256 != ContentHash.Prefix + Convert.ToHexStringLower(SHA256.HashData(sent.ToArray())))
            {
                server.Mismatched.TryAdd(request.UploadId, true);
                return new TusUploadOutcome(TusUploadResult.HashMismatch, null);
            }

            server.Done.TryAdd(request.UploadId, true);
            return new TusUploadOutcome(TusUploadResult.Created, Guid.NewGuid());
        }
    }

    /// <summary>One run at a time; every file of its plan is an upload.</summary>
    private sealed class Server : IBackupProtocolClient
    {
        private readonly Dictionary<Guid, (string Source, string Path, long Size, string Sha256, string UploadId)> _entries = [];
        private readonly Dictionary<Guid, ManifestBatchResponse> _accepted = [];
        private readonly Dictionary<Guid, int> _replans = [];
        private Guid? _run;

        public readonly ConcurrentDictionary<string, bool> Done = new();
        public readonly ConcurrentDictionary<string, bool> Mismatched = new();
        public readonly List<CompleteRunRequest> Completes = [];
        public readonly List<CancelRunRequest> Cancels = [];
        public Action? OnClose;
        public bool LoseCompleteResponse;
        public int Opened;
        public RunState State = RunState.Planning;

        private RunDto Run(bool resumed) =>
            new(_run!.Value, JobId, State, null, 1, default, _accepted.Count, _entries.Count, resumed);

        public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct)
        {
            var resumed = _run is not null && State is RunState.Planning or RunState.Uploading;
            if (!resumed)
            {
                _run = Guid.NewGuid();
                State = RunState.Planning;
                Opened++;
                _accepted.Clear();
                _entries.Clear();
            }

            return Task.FromResult(Run(resumed));
        }

        public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => Task.FromResult(Run(false));

        public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct)
        {
            if (!_accepted.TryGetValue(batch.BatchId, out var response))
            {
                var results = new List<FileEntryResult>();
                for (var i = 0; i < batch.Entries.Count; i++)
                {
                    var entry = batch.Entries[i];
                    var id = Guid.NewGuid();
                    _entries[id] = (entry.Source, entry.Path, entry.Size, entry.Sha256, $"{id}:0");
                    results.Add(new FileEntryResult(i, id, FileEntryResults.Upload, $"{id}:0"));
                }

                response = new ManifestBatchResponse(batch.BatchId, results, []);
                _accepted.Add(batch.BatchId, response);
            }

            return Task.FromResult(response);
        }

        public Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct)
        {
            State = RunState.Uploading;
            OnClose?.Invoke();
            return Task.FromResult<ClosePlanOutcome>(new ClosePlanOutcome.Uploading(_entries.Count, 0, null));
        }

        public async IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var (id, e) in _entries.ToList())
            {
                if (!Done.ContainsKey(e.UploadId) && !Mismatched.ContainsKey(e.UploadId))
                    yield return new PendingUploadDto(id, e.Source, e.Path, e.Size, e.Sha256.Replace(ContentHash.Prefix, "", StringComparison.Ordinal), e.UploadId);
            }
        }

        public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct)
        {
            var entry = _entries[request.EntryId];
            var attempt = _replans[request.EntryId] = _replans.GetValueOrDefault(request.EntryId) + 1;
            if (attempt >= 3)
                return Task.FromResult(new ReplanResponse("skipped", null, ProtocolErrorCodes.FileChanging));
            var uploadId = $"{request.EntryId}:{attempt}";
            _entries[request.EntryId] = (entry.Source, entry.Path, request.Size, request.Sha256, uploadId);
            return Task.FromResult(new ReplanResponse(FileEntryResults.Upload, uploadId));
        }

        public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct)
        {
            Completes.Add(request);
            State = RunState.Completed;
            if (LoseCompleteResponse)
            {
                LoseCompleteResponse = false;
                throw new HttpRequestException("lost");
            }

            var stats = new RunStats(0, 0, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>(), new Dictionary<string, int>(), 0, 0, 0);
            return Task.FromResult(new RunReport(runId, State, stats, []));
        }

        public Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct)
        {
            Cancels.Add(request);
            State = request.Failed ? RunState.Failed : RunState.Cancelled;
            return Task.CompletedTask;
        }

        public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
    }
}
