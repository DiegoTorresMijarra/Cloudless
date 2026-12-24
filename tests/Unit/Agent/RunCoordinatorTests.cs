using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0198: the planning and closing phases of a run, with a scripted server.</summary>
public sealed class RunCoordinatorTests : IAsyncLifetime
{
    private const string Folder = "/mnt/disk/docs";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid JobId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly string _stateFolder = Directory.CreateTempSubdirectory("run-coordinator-").FullName;
    private readonly InMemoryFileSystem _files = new();
    private readonly Clock _time = new();
    private readonly ScriptedServer _server = new();
    private readonly List<string> _log = [];
    private SqliteAgentStateStore _state = null!;
    private AgentJob _job = Job(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private ProtocolLimits _limits = Limits();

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
    public async Task The_plan_goes_in_batches_and_the_close_is_repeated_while_the_server_links()
    {
        Write(5);
        _limits = Limits(batch: 2);
        _server.Result = e => e.Path == "f0004" ? "link" : "unchanged";
        _server.Closes.Enqueue(new ClosePlanOutcome.Linking(0, 1));

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal([2, 2, 1], _server.Batches.Select(b => b.Entries.Count));
        Assert.Equal([new ClosePlanRequest(3, 5, 0), new ClosePlanRequest(3, 5, 0)], _server.CloseRequests);
        // The link may still fail at the close: it waits for the report of the run.
        Assert.All(
            await IndexAsync(),
            e => Assert.Equal(e.RelativePath == "f0004" ? IndexEntryState.Pending : IndexEntryState.Confirmed, e.State));
        Assert.Equal(LocalRunPhase.Uploading, (await _state.GetRunAsync(result.LocalRunId!.Value, Ct))!.Phase);
        Assert.Equal(_time.GetUtcNow(), (await SourceAsync()).LastFullVerifyAt);
    }

    [Fact]
    public async Task A_link_stays_pending_until_the_close_answers_200()
    {
        Write(1);
        _server.Result = _ => "link";
        _server.OnClose = () => throw new HttpRequestException("cut");

        await Assert.ThrowsAsync<HttpRequestException>(RunAsync);

        Assert.Equal(IndexEntryState.Pending, Assert.Single(await IndexAsync()).State);
        Assert.Null((await SourceAsync()).LastFullVerifyAt);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)] // a repeated close may no longer count what it converted
    public async Task A_link_the_close_turns_into_an_upload_is_not_confirmed(int converted)
    {
        Write(2);
        _server.Result = _ => "link";
        _server.Converted.Add("f0001");
        _server.Closes.Enqueue(new ClosePlanOutcome.Uploading(converted, converted, null));

        var result = await RunAsync();

        Assert.All(await IndexAsync(), e => Assert.Equal(IndexEntryState.Pending, e.State));
        var upload = (await _state.GetRunEntriesAsync(result.LocalRunId!.Value, Ct)).Single(e => e.RelativePath == "f0001");
        Assert.Equal(("upload", "up-f0001"), (upload.Result, upload.UploadId));
    }

    [Fact]
    public async Task A_cut_after_the_close_confirms_nothing_until_the_uploads_are_listed()
    {
        Write(2);
        _server.Result = e => e.Path == "f0000" ? "upload" : "link";
        _server.Converted.Add("f0001");
        _server.CutListing = true;

        await Assert.ThrowsAsync<HttpRequestException>(RunAsync);
        Assert.All(await IndexAsync(), e => Assert.Equal(IndexEntryState.Pending, e.State));
        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(IndexEntryState.Pending, Assert.Single(await IndexAsync()).State);
        Assert.Equal(
            ["upload", "upload"],
            (await _state.GetRunEntriesAsync(result.LocalRunId!.Value, Ct)).Select(e => e.Result));
    }

    [Theory]
    [InlineData("upload")]
    [InlineData("error")]
    [InlineData("denied")]
    public async Task A_confirmed_file_the_server_does_not_have_is_sent_again_after_its_run_dies(string answer)
    {
        Write(2);
        await RunAsync();
        await CompleteAsync();
        _time.Advance(TimeSpan.FromDays(7));
        _server.Result = e => e.Path == "f0000" ? answer : "unchanged";

        await RunAsync();

        Assert.Equal(
            [IndexEntryState.Pending, IndexEntryState.Confirmed],
            (await IndexAsync()).OrderBy(e => e.RelativePath, StringComparer.Ordinal).Select(e => e.State));

        // The run dies before anything is uploaded; the next one is a normal one.
        _server.End();
        _server.Batches.Clear();
        _time.Advance(TimeSpan.FromMinutes(1));

        await RunAsync();

        Assert.Equal(["f0000"], _server.Batches.SelectMany(b => b.Entries).Select(e => e.Path));
    }

    [Theory]
    [InlineData(false)] // the batch never arrived
    [InlineData(true)] // the batch arrived and its answer was lost
    public async Task A_cut_batch_is_sent_again_with_the_same_id_and_content(bool arrived)
    {
        Write(3);
        _limits = Limits(batch: 2);
        _server.CutBatch = (2, arrived);

        await Assert.ThrowsAsync<HttpRequestException>(RunAsync);
        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(3, _server.Sent.Count);
        Assert.Equal(Json(_server.Sent[1]), Json(_server.Sent[2]));
        Assert.Equal(new ClosePlanRequest(2, 3, 0), _server.CloseRequests[^1]);
        Assert.Equal(3, (await IndexAsync()).Count);
    }

    [Fact]
    public async Task A_reused_batch_id_is_redone_with_another_one_and_logged()
    {
        Write(1);
        _server.RejectBatchIdOnce = true;

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.NotEqual(_server.Sent[0].BatchId, _server.Sent[1].BatchId);
        Assert.Contains(_log, l => l.Contains("batch_id_reused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_incomplete_plan_resends_the_batches()
    {
        Write(3);
        _limits = Limits(batch: 2);
        _server.Closes.Enqueue(new ClosePlanOutcome.Incomplete(new ClosePlanRequest(2, 3, 0), new ClosePlanRequest(1, 2, 0)));

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(4, _server.Sent.Count);
    }

    [Fact]
    public async Task A_plan_too_large_leaves_the_rest_for_a_continuation_that_does_not_rescan()
    {
        Write(5);
        _limits = Limits(plan: 3);

        await RunAsync();

        Assert.Equal(3, _server.Batches.Sum(b => b.Entries.Count));
        Assert.Equal(2, (await _state.GetPendingPlanAsync(JobId, Ct)).Count);
        Assert.Null((await SourceAsync()).LastFullVerifyAt);

        await CompleteAsync();
        _server.Sent.Clear();
        _server.Batches.Clear();
        Write("late", "added after the scan");
        await RunAsync();

        Assert.Equal(["f0003", "f0004"], _server.Batches.SelectMany(b => b.Entries).Select(e => e.Path));
        Assert.Empty(await _state.GetPendingPlanAsync(JobId, Ct));
        Assert.Equal(_time.GetUtcNow(), (await SourceAsync()).LastFullVerifyAt);
    }

    [Fact]
    public async Task A_continuation_of_deletions_only_sends_them_in_batches_of_one_run()
    {
        Write(5);
        await RunAsync();
        await CompleteAsync();
        for (var i = 0; i < 4; i++)
            _files.Remove(new LocalPath($"{Folder}/f{i:D4}"));
        Write("new", "x");
        _limits = Limits(batch: 3, plan: 3);
        _server.Batches.Clear();

        await RunAsync();
        Assert.Equal((1, 0), (_server.Batches.Sum(b => b.Entries.Count), _server.Batches.Sum(b => b.Deletions.Count)));
        Assert.Equal(4, (await _state.GetPendingPlanAsync(JobId, Ct)).Count);
        await CompleteAsync();
        _server.Batches.Clear();

        await RunAsync();

        Assert.Equal([3], _server.Batches.Select(b => b.Deletions.Count));
        Assert.Single(await _state.GetPendingPlanAsync(JobId, Ct));
        await CompleteAsync();
        _server.Batches.Clear();

        await RunAsync();

        Assert.Equal([1], _server.Batches.Select(b => b.Deletions.Count));
        Assert.Empty(await _state.GetPendingPlanAsync(JobId, Ct));
        Assert.Equal(4, (await IndexAsync()).Count(e => e.State == IndexEntryState.DeletionReported));
    }

    [Fact]
    public async Task A_continuation_that_accepts_nothing_opens_no_other()
    {
        Write(4);
        _limits = Limits(plan: 2);
        await RunAsync();
        await CompleteAsync();
        _limits = Limits(plan: 1);
        _server.Result = _ => "error";

        await RunAsync();

        Assert.Empty(await _state.GetPendingPlanAsync(JobId, Ct));
    }

    [Fact]
    public async Task A_file_that_reappears_before_the_resend_of_its_deletion_replans_the_run()
    {
        Write(2);
        await RunAsync();
        await CompleteAsync();
        _files.Remove(new LocalPath($"{Folder}/f0000"));
        _server.Batches.Clear();
        _server.Sent.Clear();
        _server.CutBatch = (1, false);
        await Assert.ThrowsAsync<HttpRequestException>(RunAsync);
        Write("f0000", "back");

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Single(_server.Cancels);
        Assert.Empty(_server.Batches.SelectMany(b => b.Deletions));
    }

    [Fact]
    public async Task Without_quota_the_run_fails_and_the_missing_bytes_are_noted()
    {
        Write(1);
        _server.Result = _ => "upload";
        _server.Closes.Enqueue(new ClosePlanOutcome.QuotaExceeded([new QuotaShortfall("space", 100, 40, 60)]));

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.QuotaExceeded, result.Status);
        var note = Assert.Single(await _state.GetStatusNotesAsync(Ct));
        Assert.Contains("\"missingBytes\":60", note.Json, StringComparison.Ordinal);
        Assert.Empty(await _state.GetUnfinishedRunsAsync(Ct));
        Assert.Empty(await IndexAsync());
    }

    [Theory]
    [InlineData(ProtocolErrorCodes.JobDisabled)]
    [InlineData(ProtocolErrorCodes.JobTargetUnavailable)]
    [InlineData(ProtocolErrorCodes.JobNotAuthorized)]
    [InlineData(ProtocolErrorCodes.RunLimitExceeded)]
    public async Task A_job_the_server_does_not_open_is_not_scanned(string code)
    {
        Write(1);
        _server.OpenError = new ProtocolException(HttpStatusCode.Forbidden, code, false, TimeSpan.FromMinutes(5), null);

        var result = await RunAsync();

        Assert.Equal((PlanningStatus.Rejected, code, TimeSpan.FromMinutes(5)), (result.Status, result.Code, result.RetryAfter));
        Assert.Empty(await _state.GetSourceStatesAsync(Ct));
    }

    [Fact]
    public async Task A_run_cancelled_on_the_server_ends_the_local_one()
    {
        Write(1);
        _server.BatchError = new ProtocolException(HttpStatusCode.Conflict, ProtocolErrorCodes.RunNotActive, false, null, null);
        _server.State = RunState.Cancelled;

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.RunEnded, result.Status);
        Assert.Equal(LocalRunPhase.Cancelled, (await _state.GetRunAsync(result.LocalRunId!.Value, Ct))!.Phase);
    }

    [Fact]
    public async Task A_large_run_that_ends_before_the_plan_closes_keeps_no_rest_to_continue_with()
    {
        Write(5);
        _limits = Limits(plan: 3);
        _server.BatchError = new ProtocolException(HttpStatusCode.Conflict, ProtocolErrorCodes.RunNotActive, false, null, null);
        _server.State = RunState.Cancelled;

        var result = await RunAsync();

        Assert.Equal(PlanningStatus.RunEnded, result.Status);
        Assert.Empty(await _state.GetPendingPlanAsync(JobId, Ct));
    }

    [Fact]
    public async Task A_run_opened_with_an_older_revision_of_the_job_is_cancelled_before_planning()
    {
        Write(1);
        await _server.OpenRunAsync(new OpenRunRequest(JobId, RunTrigger.Scheduled), Ct);
        _server.JobRevision = 2;
        _job = _job with { Revision = 2 };

        var result = await RunAsync();

        Assert.Single(_server.Cancels);
        Assert.Equal(2, (await _state.GetRunAsync(result.LocalRunId!.Value, Ct))!.JobRevision);
    }

    [Fact]
    public async Task Nothing_is_planned_with_a_job_older_than_the_one_of_the_run()
    {
        Write(1);
        _server.JobRevision = 2;

        await Assert.ThrowsAsync<JobOutdatedException>(RunAsync);

        Assert.Empty(_server.Sent);
        Assert.Empty(_server.Cancels);
        Assert.Empty(await _state.GetUnfinishedRunsAsync(Ct));
    }

    [Fact]
    public async Task Reconciliation_sends_the_full_plan_when_due_or_when_the_destination_changes()
    {
        Write(2);
        await RunAsync();
        await CompleteAsync();
        _server.Batches.Clear();
        await RunAsync();
        Assert.Empty(_server.Batches);
        await CompleteAsync();

        var reads = 0;
        _files.Opened = _ => reads++;
        _job = Job(Guid.NewGuid());
        await RunAsync();

        Assert.Equal(2, _server.Batches.SelectMany(b => b.Entries).Count());
        Assert.Equal(0, reads);
        await CompleteAsync();
        _server.Batches.Clear();
        _time.Advance(TimeSpan.FromDays(7));

        await RunAsync();

        Assert.Equal(2, _server.Batches.SelectMany(b => b.Entries).Count());
        Assert.Equal(_time.GetUtcNow(), (await SourceAsync()).LastFullVerifyAt);
    }

    [Fact]
    public async Task A_renamed_source_keeps_its_index_and_sends_the_full_plan_under_the_new_name()
    {
        Write(2);
        await RunAsync();
        await CompleteAsync();
        _server.Batches.Clear();
        _job = _job with { Sources = [new AgentJobSource("Papers", Folder, null)] };

        await RunAsync();

        Assert.Equal(["Papers", "Papers"], _server.Batches.SelectMany(b => b.Entries).Select(e => e.Source));
        Assert.Empty(await IndexAsync());
        Assert.Equal(2, (await _state.GetIndexEntriesAsync(JobId, "Papers", Ct)).Count);
    }

    [Fact]
    public async Task An_unreadable_folder_does_not_keep_the_reconciliation_open_nor_deletes_what_it_hides()
    {
        Write(1);
        Write("locked/a", "hidden later");
        await RunAsync();
        await CompleteAsync();
        _files.DenyRead(new LocalPath($"{Folder}/locked"));
        _time.Advance(TimeSpan.FromDays(7));
        _server.Batches.Clear();

        await RunAsync();

        Assert.Empty(_server.Batches.SelectMany(b => b.Deletions));
        var source = await SourceAsync();
        Assert.False(source.LastScanComplete);
        Assert.False(source.FullVerifyRequired);
        Assert.Equal(_time.GetUtcNow(), source.LastFullVerifyAt);
    }

    [Fact]
    public async Task A_last_reconciliation_dated_in_the_future_counts_as_due()
    {
        Write(2);
        await RunAsync();
        await CompleteAsync();
        await _state.SaveSourceStateAsync(await SourceAsync() with { LastFullVerifyAt = _time.GetUtcNow().AddDays(30) }, Ct);
        _server.Batches.Clear();

        await RunAsync();

        Assert.Equal(2, _server.Batches.SelectMany(b => b.Entries).Count());
        Assert.Equal(_time.GetUtcNow(), (await SourceAsync()).LastFullVerifyAt);
    }

    // ----

    private Task<PlanningResult> RunAsync() =>
        new RunCoordinator(_server, _state, _files, new FakeProcessEnvironment(), _time, null, _log.Add)
            .RunAsync(_job, _limits, RunTrigger.Scheduled, Ct);

    /// <summary>What the uploading phase will do at its end: the run is over on both sides.</summary>
    private async Task CompleteAsync()
    {
        foreach (var run in await _state.GetUnfinishedRunsAsync(Ct))
            await _state.SaveRunAsync(run with { Phase = LocalRunPhase.Done, FinishedAt = _time.GetUtcNow() }, Ct);
        _server.End();
        _time.Advance(TimeSpan.FromMinutes(1));
    }

    private void Write(int count)
    {
        for (var i = 0; i < count; i++)
            Write($"f{i:D4}", $"content {i}");
    }

    private void Write(string name, string content) =>
        _files.WriteFile(new LocalPath($"{Folder}/{name}"), Encoding.UTF8.GetBytes(content));

    private Task<IReadOnlyList<IndexEntry>> IndexAsync() => _state.GetIndexEntriesAsync(JobId, "Docs", Ct);

    private async Task<SourceState> SourceAsync() => (await _state.GetSourceStateAsync(JobId, "Docs", Ct))!;

    private static string Json(ManifestBatchRequest batch) => JsonSerializer.Serialize(batch, ProtocolJson.Options);

    private static AgentJob Job(Guid deviceRoot) => new(
        JobId, "Docs", 1, true, deviceRoot, DeleteMode.Propagate,
        new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", false, false),
        [new AgentJobSource("Docs", Folder, null)], null, false);

    private static ProtocolLimits Limits(int batch = 1000, int plan = 200_000) =>
        new(batch, 1 << 20, plan, 1024, 64, 1 << 30, 1 << 23, 4, 600, 600, 60, 7, 60, 2);

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;

        // The waits of the coordinator fire at once.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    /// <summary>One run at a time; stores each accepted batch and answers it again when resent.</summary>
    private sealed class ScriptedServer : IBackupProtocolClient
    {
        private readonly Dictionary<Guid, ManifestBatchResponse> _accepted = [];
        private Guid? _run;
        private int _arrivals;

        public readonly List<ManifestBatchRequest> Sent = [];
        public readonly List<ManifestBatchRequest> Batches = [];
        public readonly List<ClosePlanRequest> CloseRequests = [];
        public readonly List<CancelRunRequest> Cancels = [];
        public readonly Queue<ClosePlanOutcome> Closes = new();
        public Func<ManifestFileEntry, string> Result = _ => "unchanged";
        public readonly HashSet<string> Converted = [];
        public bool CutListing;
        public (int Number, bool Arrived)? CutBatch;
        public bool RejectBatchIdOnce;
        public Action? OnClose;
        public ProtocolException? OpenError;
        public ProtocolException? BatchError;
        public RunState State = RunState.Planning;
        public int JobRevision = 1;
        private int _revision;

        public void End() => (_run, State) = (null, RunState.Planning);

        private RunDto Run(bool resumed) => new(
            _run!.Value, JobId, State, null, _revision, default,
            resumed ? _accepted.Count : 0, resumed ? _accepted.Values.Sum(r => r.Entries.Count) : 0, resumed);

        public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct)
        {
            if (OpenError is not null)
                throw OpenError;
            var resumed = _run is not null;
            if (!resumed)
            {
                _run = Guid.NewGuid();
                _revision = JobRevision;
                _accepted.Clear();
            }

            return Task.FromResult(Run(resumed));
        }

        public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => Task.FromResult(Run(false));

        public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct)
        {
            Sent.Add(batch);
            var cut = CutBatch is { } c && ++_arrivals == c.Number;
            if (cut && !CutBatch!.Value.Arrived)
            {
                CutBatch = null;
                throw new HttpRequestException("cut");
            }

            if (BatchError is not null)
                throw BatchError;
            if (RejectBatchIdOnce)
            {
                RejectBatchIdOnce = false;
                throw new ProtocolException(HttpStatusCode.Conflict, ProtocolErrorCodes.BatchIdReused, false, null, null);
            }

            if (!_accepted.TryGetValue(batch.BatchId, out var response))
            {
                Batches.Add(batch);
                response = new ManifestBatchResponse(
                    batch.BatchId,
                    [.. batch.Entries.Select((e, i) => new FileEntryResult(i, Guid.NewGuid(), Result(e)))],
                    [.. batch.Deletions.Select((_, i) => new DeletionEntryResult(i, Guid.NewGuid(), "accepted"))]);
                _accepted.Add(batch.BatchId, response);
            }

            if (cut)
            {
                CutBatch = null;
                throw new HttpRequestException("cut");
            }

            return Task.FromResult(response);
        }

        public Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct)
        {
            CloseRequests.Add(request);
            OnClose?.Invoke();
            var outcome = Closes.TryDequeue(out var scripted) ? scripted : new ClosePlanOutcome.Uploading(0, 0, null);
            if (outcome is ClosePlanOutcome.QuotaExceeded)
                _run = null;
            if (outcome is ClosePlanOutcome.Uploading)
                State = RunState.Uploading;
            return Task.FromResult(outcome);
        }

        public Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct)
        {
            Cancels.Add(request);
            End();
            return Task.CompletedTask;
        }

        public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct) => throw new NotSupportedException();
        public async IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            if (CutListing)
            {
                CutListing = false;
                throw new HttpRequestException("cut");
            }

            foreach (var batch in Batches.Where(b => _accepted.ContainsKey(b.BatchId)))
            {
                foreach (var answer in _accepted[batch.BatchId].Entries)
                {
                    var entry = batch.Entries[answer.Index];
                    if (answer.Result == "upload" || Converted.Contains(entry.Path))
                        yield return new PendingUploadDto(answer.EntryId!.Value, entry.Source, entry.Path, entry.Size, entry.Sha256, "up-" + entry.Path);
                }
            }
        }
        public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
    }
}
