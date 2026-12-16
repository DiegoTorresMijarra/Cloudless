using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0118: the handlers of the Ingest events and <see cref="ReplanEntry"/>.</summary>
public sealed class UploadResultTests
{
    private const string Old = "a";
    private static readonly string NewHash = new('b', 64);
    private const string NewMtime = "2026-12-10T08:00:00Z";

    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public MemoryPlan Plan { get; } = new();
        public BackupRun Run { get; private set; } = null!;
        public BackupRunEntry Entry { get; private set; } = null!;
        public Guid Reservation { get; } = Guid.NewGuid();
        public Func<string, PathLookup> Lookup { get; set; } = _ => new PathLookup.Missing();
        public bool Linkable { get; set; }
        public QuotaReservationExtendResult ExtendAnswer { get; set; } = QuotaReservationExtendResult.Extended;
        public Func<CommitVersionRequest, CommitVersionResult> Commit { get; set; } = _ => new CommitVersionResult.Busy();
        public UploadStatus? Status { get; set; }
        public int StatusCalls { get; private set; }
        public List<(UploadGrant Grant, bool Ready)> Registered { get; } = [];
        public List<CommitVersionRequest> Commits { get; } = [];

        public async Task InitAsync(RunState? finish = null)
        {
            var job = await World.StoredJobAsync();
            Run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, JobWorld.Now.AddMinutes(-5));
            Run.BeginClosing(JobWorld.Now.AddMinutes(-4));
            Run.BeginLinking(Reservation, 100, JobWorld.Now.AddMinutes(-3));
            Run.ActivateUploads(JobWorld.Now.AddMinutes(-2));
            World.Runs.Stored.Add(Run);
            var batch = new BatchId(Guid.NewGuid());
            Plan.Batches.Add(new BackupRunBatch { RunId = Run.Id, BatchId = batch, EntryCount = 1, ReceivedAt = JobWorld.Now });
            Entry = Add(batch, "photo.jpg", EntryState.Planned);
            Entry.UploadId = new UploadId("up-1");
            if (finish is not null) Run.Cancel(EndReasons.UserStopped, JobWorld.Now.AddMinutes(-1));
        }

        public BackupRunEntry Add(BatchId batch, string name, EntryState state)
        {
            var e = new BackupRunEntry
            {
                RunId = Run.Id, EntryId = new EntryId(Guid.NewGuid()), Seq = Plan.Entries.Count + 1, BatchId = batch, Kind = EntryKind.File, SourceName = "DCIM",
                RelativePath = name, NormalizedKey = new NormalizedKey(name), Size = 10, Classification = EntryClassification.Upload, Sha256 = new string('a', 64),
                SourceMTime = JobWorld.Now.AddDays(-1), State = state, ReservedShareBytes = 10,
            };
            Plan.Entries.Add(e);
            return e;
        }

        public UploadResultHandlers Handlers() =>
            new(Plan, World.Runs, new InlineUnitOfWork(), World.Settings, World.Clock);

        public ReplanEntry Replan()
        {
            var (ingestion, g) = Fake<IStorageIngestion>.Create();
            g.Members[nameof(IStorageIngestion.GetCurrentFilesAsync)] = a => (IReadOnlyList<PathLookup>)[.. ((IReadOnlyList<string>)a[1]!).Select(Lookup)];
            g.Members[nameof(IStorageIngestion.IsBlobLinkableAsync)] = _ => Linkable;
            g.Members[nameof(IStorageIngestion.ExtendQuotaReservationAsync)] = _ => ExtendAnswer;
            g.Members[nameof(IStorageIngestion.EnsureFolderPathAsync)] = _ => new FolderResult.Ok(Guid.NewGuid());
            g.Members[nameof(IStorageIngestion.CommitVersionAsync)] = a =>
            {
                var r = (CommitVersionRequest)a[1]!;
                Commits.Add(r);
                return Commit(r);
            };
            var (uploads, u) = Fake<IIngestUploads>.Create();
            u.Members[nameof(IIngestUploads.RegisterAsync)] = a =>
            {
                var grants = (IReadOnlyList<UploadGrant>)a[0]!;
                Registered.AddRange(grants.Select(x => (x, (bool)a[1]!)));
                return (IReadOnlyList<RegisteredUpload>)[.. grants.Select(x => new RegisteredUpload(x.GrantKey, "up-" + x.GrantKey))];
            };
            var (queries, q) = Fake<IIngestQueries>.Create();
            q.Members[nameof(IIngestQueries.GetAsync)] = _ =>
            {
                StatusCalls++;
                return Status;
            };
            return new ReplanEntry(World.Support(), World.Runs, Plan, new InlineUnitOfWork(), ingestion, uploads, queries, new FixedLimits(),
                new ReservationExtender(ingestion, World.Settings, new BackupReservationTracker(), World.Terminator(), World.Clock));
        }

        public Task<JobOutcome<ReplanResult>> ReplanAsync(string? sha = null, long size = 20, string? mtime = NewMtime, Guid? entry = null, CurrentPrincipal? principal = null) =>
            Replan().ExecuteAsync(principal ?? World.DevicePrincipal, Run.Id.Value, new ReplanCommand(entry ?? Entry.EntryId.Value, size, mtime, sha ?? "sha256:" + NewHash), "10.0.0.1", default);

        public UploadCommitted Committed(string result = "created", Guid? version = null) =>
            new("up-1", Run.Id.Value, Entry.EntryId.Value + ":0", result, version ?? Guid.NewGuid(), Guid.NewGuid(), 10);

        public UploadFailed Failed(string code) => new("up-1", Run.Id.Value, Entry.EntryId.Value + ":0", code);

        public void Mismatch(int attempts)
        {
            Entry.State = EntryState.HashMismatch;
            Entry.ErrorCode = "hash_mismatch";
            Entry.Attempts = attempts;
        }
    }

    // ---- Handlers ----

    [Fact]
    public async Task Committed_sets_the_entry_and_counts_once_even_when_delivered_twice()
    {
        var r = new Rig();
        await r.InitAsync();
        var version = Guid.NewGuid();
        var @event = r.Committed("created", version);

        await r.Handlers().HandleAsync(@event, default);
        await r.Handlers().HandleAsync(@event, default);

        Assert.Equal(EntryState.Uploaded, r.Entry.State);
        Assert.Equal(version, r.Entry.VersionId);
        Assert.Equal(1, r.Run.Stat("uploaded"));
        Assert.Equal(10, r.Run.Stat("uploadedBytes"));
        Assert.Equal(JobWorld.Now, r.Run.LastActivityAt);
    }

    [Fact]
    public async Task Committed_unchanged_counts_as_unchanged_and_not_uploaded()
    {
        var r = new Rig();
        await r.InitAsync();

        await r.Handlers().HandleAsync(r.Committed("unchanged"), default);

        Assert.Equal(EntryState.Uploaded, r.Entry.State);
        Assert.Equal(0, r.Run.Stat("uploaded"));
        Assert.Equal(1, r.Run.Stat("unchanged"));
    }

    [Fact]
    public async Task Committed_after_the_Run_ended_only_adds_to_lateCommits_once()
    {
        var r = new Rig();
        await r.InitAsync(RunState.Cancelled);
        var @event = r.Committed();

        await r.Handlers().HandleAsync(@event, default);
        await r.Handlers().HandleAsync(@event, default);

        Assert.Equal(1, r.Run.Stat("lateCommits"));
        Assert.Equal(0, r.Run.Stat("uploaded"));
        Assert.Equal(RunState.Cancelled, r.Run.State);
    }

    [Fact]
    public async Task Committed_of_an_unknown_upload_is_ignored()
    {
        var r = new Rig();
        await r.InitAsync();

        await r.Handlers().HandleAsync(r.Committed() with { UploadId = "not-ours" }, default);

        Assert.Equal(EntryState.Planned, r.Entry.State);
        Assert.Equal(0, r.Run.Stat("uploaded"));
    }

    [Fact]
    public async Task Failed_hash_mismatch_marks_the_entry_without_counting_an_error()
    {
        var r = new Rig();
        await r.InitAsync();

        await r.Handlers().HandleAsync(r.Failed("hash_mismatch"), default);
        await r.Handlers().HandleAsync(r.Failed("hash_mismatch"), default);

        Assert.Equal(EntryState.HashMismatch, r.Entry.State);
        Assert.Equal("hash_mismatch", r.Entry.ErrorCode);
        Assert.Equal(0, r.Run.Stat("errorsByCode", "hash_mismatch"));
        Assert.Empty(r.Plan.Issues);
    }

    [Fact]
    public async Task Failed_with_another_code_fails_the_entry_counts_the_error_and_records_an_issue()
    {
        var r = new Rig();
        await r.InitAsync();

        await r.Handlers().HandleAsync(r.Failed("name_conflict"), default);
        await r.Handlers().HandleAsync(r.Failed("name_conflict"), default);

        Assert.Equal(EntryState.Failed, r.Entry.State);
        Assert.Equal("name_conflict", r.Entry.ErrorCode);
        Assert.Equal(1, r.Run.Stat("errorsByCode", "name_conflict"));
        var issue = Assert.Single(r.Plan.Issues);
        Assert.Equal("name_conflict", issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public async Task Failed_after_the_Run_ended_changes_nothing()
    {
        var r = new Rig();
        await r.InitAsync(RunState.Cancelled);

        await r.Handlers().HandleAsync(r.Failed("hash_mismatch"), default);

        Assert.Equal(EntryState.Planned, r.Entry.State);
    }

    // ---- ReplanEntry ----

    [Theory]
    [InlineData(QuotaReservationExtendResult.Released)]
    [InlineData(QuotaReservationExtendResult.NotFound)]
    public async Task Replan_with_the_reservation_gone_answers_run_not_active_and_abandons_the_run(QuotaReservationExtendResult answer)
    {
        var r = new Rig { ExtendAnswer = answer };
        await r.InitAsync();
        r.Mismatch(1);

        var outcome = await r.ReplanAsync();

        Assert.Equal(JobErrorCodes.RunNotActive, outcome.Code);
        Assert.Equal(RunState.Abandoned, r.Run.State);
        Assert.Equal(EndReasons.ReservationReleased, r.Run.EndReason);
    }

    [Fact]
    public async Task Replan_with_one_previous_failure_registers_a_new_ready_upload_and_counts_the_attempt()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);

        var outcome = await r.ReplanAsync();

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("upload", outcome.Value!.Result);
        var (grant, ready) = Assert.Single(r.Registered);
        Assert.True(ready);
        Assert.Equal(r.Entry.EntryId.Value + ":2", grant.GrantKey);
        Assert.Equal(r.Reservation, grant.QuotaReservationId);
        Assert.Equal(10, grant.ReservedShareBytes);
        Assert.Equal(NewHash, grant.Sha256);
        Assert.Equal(20, grant.Size);
        Assert.Equal("up-" + grant.GrantKey, outcome.Value.UploadId);
        Assert.Equal(2, r.Entry.Attempts);
        Assert.Equal(EntryState.Planned, r.Entry.State);
        Assert.Equal(new UploadId(outcome.Value.UploadId!), r.Entry.UploadId);
        Assert.Equal(NewHash, r.Entry.Sha256);
        Assert.Equal(10, r.Entry.ReservedShareBytes);
    }

    [Fact]
    public async Task Replan_at_the_third_failure_skips_the_entry_with_file_changing_and_a_warning()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(2);

        var outcome = await r.ReplanAsync();

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("skipped", outcome.Value!.Result);
        Assert.Equal("file_changing", outcome.Value.Code);
        Assert.Equal(EntryState.Skipped, r.Entry.State);
        Assert.Equal(3, r.Entry.Attempts);
        Assert.Empty(r.Registered);
        var issue = Assert.Single(r.Plan.Issues);
        Assert.Equal("file_changing", issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(1, r.Run.Stat("skippedChanging"));
    }

    [Fact]
    public async Task Replan_applies_the_limit_to_the_third_failure_not_before()
    {
        var first = new Rig();
        await first.InitAsync();
        first.Mismatch(1);
        Assert.Equal("upload", (await first.ReplanAsync()).Value!.Result);

        var second = new Rig();
        await second.InitAsync();
        second.Mismatch(2);
        Assert.Equal("skipped", (await second.ReplanAsync()).Value!.Result);
    }

    [Fact]
    public async Task Replan_with_the_same_body_answers_the_same_and_does_not_count_again()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);

        var first = await r.ReplanAsync();
        var again = await r.ReplanAsync();

        Assert.True(again.IsOk, again.Code);
        Assert.Equal(first.Value, again.Value);
        Assert.Equal(2, r.Entry.Attempts);
        Assert.Single(r.Registered);
    }

    [Fact]
    public async Task Replan_repeated_after_a_skip_answers_skipped_again()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(2);

        var first = await r.ReplanAsync();
        var again = await r.ReplanAsync();

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(3, r.Entry.Attempts);
        Assert.Single(r.Plan.Issues);
        Assert.Equal(1, r.Run.Stat("skippedChanging"));
    }

    [Fact]
    public async Task Replan_reclassifies_as_unchanged_when_the_current_Version_has_the_new_hash()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);
        r.Lookup = _ => new PathLookup.File(Guid.NewGuid(), NewHash, 20, JobWorld.Now);

        var outcome = await r.ReplanAsync();

        Assert.Equal("unchanged", outcome.Value!.Result);
        Assert.Equal(EntryState.Unchanged, r.Entry.State);
        Assert.Equal(EntryClassification.Unchanged, r.Entry.Classification);
        Assert.Null(r.Entry.UploadId);
        Assert.Empty(r.Registered);
    }

    [Fact]
    public async Task Replan_reclassifies_as_link_and_creates_the_Version_with_the_reservation_of_the_entry()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);
        r.Linkable = true;
        var version = Guid.NewGuid();
        r.Commit = _ => new CommitVersionResult.Created(version, Guid.NewGuid(), true);

        var outcome = await r.ReplanAsync();

        Assert.Equal("link", outcome.Value!.Result);
        var commit = Assert.Single(r.Commits);
        Assert.Equal(r.Reservation, commit.QuotaReservationId);
        Assert.Equal(10, commit.ReservedShareBytes);
        Assert.Equal(NewHash, commit.Sha256);
        Assert.Equal(EntryState.Linked, r.Entry.State);
        Assert.Equal(EntryClassification.Link, r.Entry.Classification);
        Assert.Equal(version, r.Entry.VersionId);
        Assert.Empty(r.Registered);
    }

    [Fact]
    public async Task Replan_falls_back_to_upload_when_the_link_cannot_be_committed()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);
        r.Linkable = true;
        r.Commit = _ => new CommitVersionResult.BlobUnavailable();

        var outcome = await r.ReplanAsync();

        Assert.Equal("upload", outcome.Value!.Result);
        Assert.Single(r.Registered);
    }

    [Fact]
    public async Task Replan_after_a_lost_event_asks_Ingest_and_accepts_the_replan()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Entry.Attempts = 1;
        r.Status = new UploadStatus("up-1", r.Run.Id.Value, r.Entry.EntryId.Value + ":0", "Failed", 0, 10, null, null, null, "hash_mismatch", null, false);

        var outcome = await r.ReplanAsync();

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("upload", outcome.Value!.Result);
        Assert.Equal(1, r.StatusCalls);
        Assert.Equal(2, r.Entry.Attempts);
    }

    [Fact]
    public async Task Replan_of_an_entry_whose_upload_did_not_fail_with_hash_mismatch_is_not_replannable()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Status = new UploadStatus("up-1", r.Run.Id.Value, r.Entry.EntryId.Value + ":0", "Receiving", 0, 10, null, null, null, null, null, false);

        var outcome = await r.ReplanAsync();

        Assert.Equal("entry_not_replannable", outcome.Code);
        Assert.Equal(0, r.Entry.Attempts);
    }

    [Fact]
    public async Task Replan_of_a_committed_entry_is_not_replannable()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Entry.State = EntryState.Uploaded;

        var outcome = await r.ReplanAsync();

        Assert.Equal("entry_not_replannable", outcome.Code);
        Assert.Empty(r.Registered);
    }

    [Fact]
    public async Task Replan_of_an_unknown_entry_is_entry_not_found()
    {
        var r = new Rig();
        await r.InitAsync();

        Assert.Equal("entry_not_found", (await r.ReplanAsync(entry: Guid.NewGuid())).Code);
    }

    [Fact]
    public async Task Replan_of_a_finished_Run_is_run_not_active()
    {
        var r = new Rig();
        await r.InitAsync(RunState.Cancelled);
        r.Mismatch(1);

        Assert.Equal("run_not_active", (await r.ReplanAsync()).Code);
    }

    [Fact]
    public async Task Replan_with_a_malformed_body_is_invalid_request()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);

        Assert.Equal("invalid_request", (await r.ReplanAsync(sha: "sha256:XYZ")).Code);
        Assert.Equal("invalid_request", (await r.ReplanAsync(mtime: "yesterday")).Code);
        Assert.Equal("invalid_request", (await r.ReplanAsync(size: -1)).Code);
        Assert.Equal(1, r.Entry.Attempts);
    }

    [Fact]
    public async Task Replan_from_another_Device_is_run_not_found_and_audited_as_denied()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Mismatch(1);
        var other = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), r.World.Owner, GlobalRole.User, null, null, SessionKind.Device);

        var outcome = await r.ReplanAsync(principal: other);

        Assert.Equal("run_not_found", outcome.Code);
        var record = Assert.Single(r.World.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(1, r.Entry.Attempts);
    }
}
