using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;
using StorageShortfall = DeviceCloud.Storage.Contracts.QuotaShortfall;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

public sealed class ClosePlanTests
{
    private const long MB = 1_000_000;

    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public MemoryPlan Plan { get; } = new();
        public BackupRun Run { get; private set; } = null!;
        public QuotaReservationResult Result { get; set; } = new QuotaReservationResult.Reserved(Guid.NewGuid());
        public List<QuotaReservationRequest> Reserved { get; } = [];
        public Action<int>? OnReserve { get; set; }
        public int ReserveCalls { get; private set; }
        public Func<string, FolderResult> Folder { get; set; } = _ => new FolderResult.Ok(Guid.NewGuid());
        /// <summary>By default the Storage is busy, so the entries stay Planned and the phase stays linking (the behavior the 0113 tests assume).</summary>
        public Func<CommitVersionRequest, CommitVersionResult> Commit { get; set; } = _ => new CommitVersionResult.Busy();
        public QuotaReservationExtendResult Extend { get; set; } = QuotaReservationExtendResult.Extended;
        public Action? OnActivate { get; set; }
        public List<string> Ensured { get; } = [];
        public List<CommitVersionRequest> Commits { get; } = [];
        public List<(Guid Reservation, DateTimeOffset ExpiresAt)> Extended { get; } = [];
        public List<(UploadGrant Grant, bool Ready)> Registered { get; } = [];
        public List<(Guid Correlation, Guid? Reservation)> Activated { get; } = [];

        // Issue 0120: the deletions of the plan.
        public Func<string, PathLookup> Lookup { get; set; } = _ => new PathLookup.File(Guid.NewGuid(), new string('b', 64), 1, JobWorld.Now);
        public Func<Guid, TrashFileResult> Trash { get; set; } = _ => new TrashFileResult.Trashed(Guid.NewGuid(), 1);
        public List<(string Path, Guid Base)> Looked { get; } = [];
        public List<(Guid File, Guid Ancestor, CurrentPrincipal Principal)> Trashed { get; } = [];
        public Guid SourceNode { get; } = Guid.NewGuid();
        public long Active { get; set; }
        public MemoryPendings Pendings { get; } = new();

        public async Task InitAsync(int declaredBatches = 1, DeleteMode mode = DeleteMode.Keep)
        {
            var job = await World.StoredJobAsync(mode: mode);
            Run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, JobWorld.Now.AddMinutes(-5));
            World.Runs.Stored.Add(Run);
            for (var i = 0; i < declaredBatches; i++) AddBatch(0, 0);
        }

        public void AddBatch(int entries, int deletions) =>
            Plan.Batches.Add(new BackupRunBatch { RunId = Run.Id, BatchId = new BatchId(Guid.NewGuid()), EntryCount = entries, DeletionCount = deletions, ReceivedAt = JobWorld.Now });

        public void AddDeletions(params string[] paths)
        {
            foreach (var path in paths)
                Plan.Entries.Add(new BackupRunEntry
                {
                    RunId = Run.Id, EntryId = new EntryId(Guid.NewGuid()), Seq = Plan.Entries.Count + 1, BatchId = Plan.Batches[0].BatchId, Kind = EntryKind.Deletion,
                    SourceName = "DCIM", RelativePath = path, NormalizedKey = new NormalizedKey(path), State = EntryState.Planned,
                });
        }

        public void AddEntries(EntryClassification c, int count, long size)
        {
            for (var i = 0; i < count; i++)
                Plan.Entries.Add(new BackupRunEntry
                {
                    RunId = Run.Id, EntryId = new EntryId(Guid.NewGuid()), Seq = Plan.Entries.Count + 1, BatchId = Plan.Batches[0].BatchId, Kind = EntryKind.File,
                    SourceName = "DCIM", RelativePath = $"{c}-{i}", NormalizedKey = new NormalizedKey($"{c}-{i}"), Size = size, Classification = c, Sha256 = new string('a', 64), SourceMTime = JobWorld.Now.AddDays(-1),
                    UploadId = c == EntryClassification.Upload ? new UploadId($"up-{i}") : null,
                    State = c == EntryClassification.Unchanged ? EntryState.Unchanged : EntryState.Planned, ReservedShareBytes = c == EntryClassification.Unchanged ? 0 : size,
                });
        }

        public ClosePlan Use()
        {
            var (ingestion, g) = Fake<IStorageIngestion>.Create();
            g.Members[nameof(IStorageIngestion.ReserveQuotaAsync)] = a =>
            {
                ReserveCalls++;
                Reserved.Add((QuotaReservationRequest)a[0]!);
                OnReserve?.Invoke(ReserveCalls);
                return Result;
            };
            g.Members[nameof(IStorageIngestion.ReleaseQuotaReservationAsync)] = a =>
            {
                World.Released.Add(((string)a[0]!, (Guid)a[1]!, (string)a[2]!));
                return 0L;
            };
            g.Members[nameof(IStorageIngestion.CountActiveFilesUnderAsync)] = _ => Active;
            g.Members[nameof(IStorageIngestion.EnsureFolderPathAsync)] = a =>
            {
                Ensured.Add((string)a[2]!);
                return Folder((string)a[2]!);
            };
            g.Members[nameof(IStorageIngestion.CommitVersionAsync)] = a =>
            {
                var request = (CommitVersionRequest)a[1]!;
                Commits.Add(request);
                return Commit(request);
            };
            g.Members[nameof(IStorageIngestion.GetCurrentFilesAsync)] = a =>
            {
                var paths = (IReadOnlyList<string>)a[1]!;
                foreach (var path in paths) Looked.Add((path, (Guid)a[0]!));
                return (IReadOnlyList<PathLookup>)[.. paths.Select(Lookup)];
            };
            g.Members[nameof(IStorageIngestion.TrashFileUnderAsync)] = a =>
            {
                Trashed.Add(((Guid)a[1]!, (Guid)a[2]!, (CurrentPrincipal)a[0]!));
                return Trash((Guid)a[1]!);
            };
            g.Members[nameof(IStorageIngestion.ExtendQuotaReservationAsync)] = a =>
            {
                Extended.Add(((Guid)a[0]!, (DateTimeOffset)a[1]!));
                return Extend;
            };
            var (uploads, u) = Fake<IIngestUploads>.Create();
            u.Members[nameof(IIngestUploads.RegisterAsync)] = a =>
            {
                var grants = (IReadOnlyList<UploadGrant>)a[0]!;
                Registered.AddRange(grants.Select(x => (x, (bool)a[1]!)));
                return (IReadOnlyList<RegisteredUpload>)[.. grants.Select(x => new RegisteredUpload(x.GrantKey, "up-" + x.GrantKey))];
            };
            u.Members[nameof(IIngestUploads.ActivateAsync)] = a =>
            {
                Activated.Add(((Guid)a[0]!, (Guid?)a[1]));
                OnActivate?.Invoke();
                return Plan.Entries.Count(e => e.Classification == EntryClassification.Upload && e.UploadId is not null);
            };
            return new ClosePlan(World.Support(), World.Runs, Plan, new InlineUnitOfWork(), ingestion, World.Terminator(), uploads, World.Jobs, Pendings, World.Events);
        }

        public Task<ClosePlanOutcome> CloseAsync(int batches = 1, int entries = 0, int deletions = 0, CurrentPrincipal? principal = null) =>
            Use().ExecuteAsync(principal ?? World.DevicePrincipal, Run.Id.Value, new ClosePlanCommand(batches, entries, deletions), "10.0.0.1", default);
    }

    private static async Task<Rig> PlanOf(int link, int upload, int unchanged, long size = MB)
    {
        var r = new Rig();
        await r.InitAsync();
        r.AddEntries(EntryClassification.Link, link, size);
        r.AddEntries(EntryClassification.Upload, upload, size);
        r.AddEntries(EntryClassification.Unchanged, unchanged, size);
        r.Plan.Batches.Clear();
        r.AddBatch(link + upload + unchanged, 0);
        return r;
    }

    [Fact]
    public async Task Reserved_reserves_only_link_and_upload_bytes_for_the_Run_and_enters_linking()
    {
        var r = await PlanOf(link: 50, upload: 20, unchanged: 100);
        var id = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(id);

        var outcome = await r.CloseAsync(entries: 170);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("linking", outcome.Value!.Phase);
        var request = Assert.Single(r.Reserved);
        Assert.Equal(70 * MB, request.Bytes);
        Assert.Equal("BackupRun", request.HolderKind);
        Assert.Equal(r.Run.Id.Value, request.HolderId);
        Assert.Equal(r.Run.SpaceId.Value, request.SpaceId);
        Assert.Equal(r.Run.UserId.Value, request.UserId);
        Assert.Equal(JobWorld.Now + TimeSpan.FromHours(7), request.ExpiresAt);
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);
        Assert.Equal(RunState.Planning, r.Run.State);
        Assert.Equal(id, r.Run.QuotaReservationId);
        Assert.Equal(70 * MB, r.Run.ReservedBytes);
        Assert.Equal((1, 170, 0), (r.Run.DeclaredBatchCount, r.Run.DeclaredEntryCount, r.Run.DeclaredDeletionCount));
    }

    [Fact]
    public async Task A_plan_with_nothing_to_store_enters_linking_without_a_reservation()
    {
        var r = await PlanOf(link: 0, upload: 0, unchanged: 3);

        var outcome = await r.CloseAsync(entries: 3);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Equal(0, r.ReserveCalls);
        Assert.Equal(PlanPhase.Done, r.Run.PlanPhase);
        Assert.Null(r.Run.QuotaReservationId);
        Assert.Equal((r.Run.Id.Value, (Guid?)null), Assert.Single(r.Activated));
    }

    [Fact]
    public async Task A_plan_with_fewer_batches_than_declared_is_plan_incomplete_with_both_counts_and_stays_open()
    {
        var r = new Rig();
        await r.InitAsync(declaredBatches: 2);

        var outcome = await r.CloseAsync(batches: 3);

        Assert.Equal("plan_incomplete", outcome.Code);
        Assert.Equal(new PlanCounts(3, 0, 0), outcome.Expected);
        Assert.Equal(new PlanCounts(2, 0, 0), outcome.Received);
        Assert.Equal(PlanPhase.Open, r.Run.PlanPhase);
        Assert.Equal(0, r.ReserveCalls);
    }

    [Fact]
    public async Task Entry_and_deletion_counts_are_compared_too()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Plan.Batches.Clear();
        r.AddBatch(5, 2);

        var outcome = await r.CloseAsync(batches: 1, entries: 5, deletions: 3);

        Assert.Equal("plan_incomplete", outcome.Code);
        Assert.Equal(new PlanCounts(1, 5, 2), outcome.Received);
        Assert.Equal(PlanPhase.Open, r.Run.PlanPhase);
    }

    [Fact]
    public async Task Insufficient_fails_the_Run_with_quota_exceeded_returns_the_shortfalls_and_runs_the_cleanup()
    {
        var r = await PlanOf(link: 0, upload: 3, unchanged: 0, size: 100 * MB);
        r.Result = new QuotaReservationResult.Insufficient([new StorageShortfall("user", 300 * MB, 100 * MB, 200 * MB), new StorageShortfall("space", 300 * MB, 50 * MB, 250 * MB)]);

        var outcome = await r.CloseAsync(entries: 3);

        Assert.Equal("quota_exceeded", outcome.Code);
        Assert.Equal([new ShortfallView("user", 300 * MB, 100 * MB, 200 * MB), new ShortfallView("space", 300 * MB, 50 * MB, 250 * MB)], outcome.Shortfalls);
        Assert.Equal(RunState.Failed, r.Run.State);
        Assert.Equal("quota_exceeded", r.Run.EndReason);
        Assert.Single(r.World.CancelledUploads);
        Assert.Contains(r.World.Events.Published, e => e is BackupRunFailed { EndReason: "quota_exceeded" });
        Assert.Contains(r.World.Audit.Records, a => a.Action == BackupAuditActions.RunFinished && a.Outcome == AuditOutcome.Succeeded);
    }

    [Fact]
    public async Task SpaceDeleting_fails_the_Run_with_space_deleting()
    {
        var r = await PlanOf(link: 1, upload: 0, unchanged: 0);
        r.Result = new QuotaReservationResult.SpaceDeleting();

        var outcome = await r.CloseAsync(entries: 1);

        Assert.Equal("space_deleting", outcome.Code);
        Assert.Equal(RunState.Failed, r.Run.State);
        Assert.Equal("space_deleting", r.Run.EndReason);
        Assert.Contains(r.World.Released, x => x.Reason == "SpaceDeleted");
    }

    [Fact]
    public async Task Released_abandons_the_Run_with_reservation_released_and_answers_run_not_active()
    {
        var r = await PlanOf(link: 1, upload: 0, unchanged: 0);
        r.Result = new QuotaReservationResult.Released();

        var outcome = await r.CloseAsync(entries: 1);

        Assert.Equal("run_not_active", outcome.Code);
        Assert.Equal(RunState.Abandoned, r.Run.State);
        Assert.Equal("reservation_released", r.Run.EndReason);
    }

    [Fact]
    public async Task Busy_answers_backup_busy_and_leaves_the_Run_closing_then_the_retry_reserves_the_same_bytes()
    {
        var r = await PlanOf(link: 2, upload: 0, unchanged: 0);
        r.Result = new QuotaReservationResult.Busy();

        var busy = await r.CloseAsync(entries: 2);

        Assert.Equal("backup_busy", busy.Code);
        Assert.Equal(PlanPhase.Closing, r.Run.PlanPhase);
        Assert.Equal(RunState.Planning, r.Run.State);

        var holder = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(holder);
        var retry = await r.CloseAsync(entries: 2);

        Assert.True(retry.IsOk, retry.Code);
        Assert.Equal(2, r.ReserveCalls);
        Assert.Equal(r.Reserved[0].Bytes, r.Reserved[1].Bytes);
        Assert.Equal(holder, r.Run.QuotaReservationId);
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);
    }

    [Fact]
    public async Task A_crash_after_the_reservation_is_resumed_by_a_repeat_that_gets_the_same_reservation()
    {
        var r = await PlanOf(link: 2, upload: 0, unchanged: 0);
        var holder = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(holder);
        r.OnReserve = n => { if (n == 1) throw new InvalidOperationException("crash"); };

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.CloseAsync(entries: 2));
        Assert.Equal(PlanPhase.Closing, r.Run.PlanPhase);

        var repeat = await r.CloseAsync(entries: 2);

        Assert.True(repeat.IsOk, repeat.Code);
        Assert.Equal(holder, r.Run.QuotaReservationId);
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);
    }

    [Fact]
    public async Task A_close_in_linking_answers_the_current_state_without_touching_Storage()
    {
        var r = await PlanOf(link: 2, upload: 0, unchanged: 0);
        await r.CloseAsync(entries: 2);

        var again = await r.CloseAsync(entries: 2);

        Assert.True(again.IsOk, again.Code);
        Assert.Equal("linking", again.Value!.Phase);
        Assert.Equal(1, r.ReserveCalls);
    }

    [Fact]
    public async Task A_terminal_Run_is_run_not_active()
    {
        var r = await PlanOf(link: 1, upload: 0, unchanged: 0);
        r.Run.Cancel(EndReasons.UserStopped, JobWorld.Now);

        var outcome = await r.CloseAsync(entries: 1);

        Assert.Equal("run_not_active", outcome.Code);
        Assert.Equal(0, r.ReserveCalls);
    }

    [Fact]
    public async Task Another_Device_gets_run_not_found_and_the_denial_is_audited()
    {
        var r = await PlanOf(link: 1, upload: 0, unchanged: 0);
        var other = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), r.World.Owner, GlobalRole.User, null, null, SessionKind.Device);

        var outcome = await r.CloseAsync(entries: 1, principal: other);

        Assert.Equal("run_not_found", outcome.Code);
        var record = Assert.Single(r.World.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(PlanPhase.Open, r.Run.PlanPhase);
    }

    // ---- Issue 0114: link phase and activation of the uploads ----

    private static async Task<Rig> LinkRig(int link, int upload = 0, Func<CommitVersionRequest, CommitVersionResult>? commit = null)
    {
        var r = await PlanOf(link, upload, unchanged: 0);
        r.Commit = commit ?? (_ => new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true));
        return r;
    }

    private static IEnumerable<BackupRunEntry> Links(Rig r) => r.Plan.Entries.Where(e => e.Classification == EntryClassification.Link);

    [Fact]
    public async Task Links_become_Versions_with_the_reservation_and_the_Run_moves_to_uploading()
    {
        var r = await LinkRig(link: 3, upload: 2);
        var reservation = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(reservation);

        var outcome = await r.CloseAsync(entries: 5);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(new ClosePlanView("uploading", null, null, 2, 0, new DeletionCounts(0, 0, 0)), outcome.Value);
        Assert.Equal(3, r.Commits.Count);
        Assert.All(r.Commits, c =>
        {
            Assert.Equal(reservation, c.QuotaReservationId);
            Assert.Equal(MB, c.ReservedShareBytes);
            Assert.Equal(r.Run.DeviceId.Value, c.DeviceId);
        });
        Assert.Equal(["DCIM"], r.Ensured.Distinct());
        Assert.All(Links(r), e =>
        {
            Assert.Equal(EntryState.Linked, e.State);
            Assert.NotNull(e.NodeId);
            Assert.NotNull(e.VersionId);
        });
        Assert.Equal((r.Run.Id.Value, reservation), Assert.Single(r.Activated));
        Assert.Equal(PlanPhase.Done, r.Run.PlanPhase);
        Assert.Equal(RunState.Uploading, r.Run.State);
        Assert.Equal(JobWorld.Now, r.Run.UploadsActivatedAt);
    }

    [Theory]
    [InlineData("NameConflict", "name_conflict")]
    [InlineData("NodeInTrash", "node_in_trash")]
    [InlineData("Denied", "denied")]
    [InlineData("QuotaExceeded", "quota_exceeded")]
    [InlineData("Invalid", "invalid_name")]
    public async Task A_commit_that_cannot_succeed_is_an_error_of_that_entry_and_the_Run_continues(string kind, string code)
    {
        var r = await LinkRig(link: 1, commit: _ => kind switch
        {
            "NameConflict" => new CommitVersionResult.NameConflict(),
            "NodeInTrash" => new CommitVersionResult.NodeInTrash(),
            "Denied" => new CommitVersionResult.Denied(),
            "QuotaExceeded" => new CommitVersionResult.QuotaExceeded("user"),
            _ => new CommitVersionResult.Invalid("invalid_name"),
        });

        var outcome = await r.CloseAsync(entries: 1);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("uploading", outcome.Value!.Phase);
        var entry = Assert.Single(Links(r));
        Assert.Equal((EntryState.Failed, code), (entry.State, entry.ErrorCode));
        var issue = Assert.Single(r.Plan.Issues);
        Assert.Equal((code, IssueSeverity.Error), (issue.Code, issue.Severity));
        Assert.Equal(RunState.Uploading, r.Run.State);
    }

    [Theory]
    [InlineData("Unchanged")]
    [InlineData("Superseded")]
    public async Task Unchanged_and_superseded_count_as_linked(string kind)
    {
        var r = await LinkRig(link: 1, commit: _ => kind == "Unchanged" ? new CommitVersionResult.Unchanged() : new CommitVersionResult.Superseded());

        var outcome = await r.CloseAsync(entries: 1);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Equal(EntryState.Linked, Assert.Single(Links(r)).State);
        Assert.Empty(r.Plan.Issues);
    }

    [Fact]
    public async Task An_unavailable_Blob_converts_the_entry_into_a_ready_upload_with_an_idempotent_grant_key()
    {
        var r = await LinkRig(link: 1, upload: 1, commit: _ => new CommitVersionResult.BlobUnavailable());
        var reservation = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(reservation);

        var outcome = await r.CloseAsync(entries: 2);

        Assert.Equal(new ClosePlanView("uploading", null, null, 2, 1, new DeletionCounts(0, 0, 0)), outcome.Value);
        var entry = r.Plan.Entries.Single(e => e.RelativePath == "Link-0");
        Assert.Equal(EntryClassification.Upload, entry.Classification);
        Assert.Equal(EntryState.Planned, entry.State);
        Assert.Equal(new UploadId($"up-{entry.EntryId.Value}:link"), entry.UploadId);
        var (grant, ready) = Assert.Single(r.Registered);
        Assert.True(ready);
        Assert.Equal(entry.EntryId.Value + ":link", entry.EntryId.Value.ToString() + ":link");
        Assert.Equal($"{entry.EntryId.Value}:link", grant.GrantKey);
        Assert.Equal((r.Run.Id.Value, reservation, MB), (grant.CorrelationId, grant.QuotaReservationId, grant.ReservedShareBytes));
        Assert.Equal(("DCIM", "Link-0", "DCIM/Link-0"), (grant.RelativeDirectory, grant.FileName, grant.NodePath));
    }

    [Fact]
    public async Task A_busy_Storage_leaves_the_entry_planned_and_the_repeat_finishes_the_phase()
    {
        var r = await LinkRig(link: 2, commit: _ => new CommitVersionResult.Busy());

        var first = await r.CloseAsync(entries: 2);

        Assert.Equal(new ClosePlanView("linking", 0, 2), first.Value);
        Assert.Empty(r.Activated);
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);
        Assert.Null(r.Run.LinkLeaseUntil);

        r.Commit = _ => new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true);
        var second = await r.CloseAsync(entries: 2);

        Assert.Equal("uploading", second.Value!.Phase);
        Assert.Single(r.Activated);
    }

    [Fact]
    public async Task A_busy_entry_does_not_loop_inside_one_pass()
    {
        var r = await LinkRig(link: 3, commit: _ => new CommitVersionResult.Busy());

        await r.CloseAsync(entries: 3);

        Assert.Equal(3, r.Commits.Count);
    }

    [Theory]
    [InlineData("NodeInTrash", "node_in_trash")]
    [InlineData("Denied", "denied")]
    public async Task A_folder_that_cannot_be_created_fails_its_entries_without_committing(string kind, string code)
    {
        var r = await LinkRig(link: 2);
        r.Folder = _ => kind == "Denied" ? new FolderResult.Denied() : new FolderResult.NodeInTrash();

        var outcome = await r.CloseAsync(entries: 2);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Empty(r.Commits);
        Assert.Single(r.Ensured);
        Assert.All(Links(r), e => Assert.Equal((EntryState.Failed, code), (e.State, e.ErrorCode)));
    }

    [Fact]
    public async Task A_busy_folder_leaves_the_entries_planned()
    {
        var r = await LinkRig(link: 2);
        r.Folder = _ => new FolderResult.Busy();

        var outcome = await r.CloseAsync(entries: 2);

        Assert.Equal(new ClosePlanView("linking", 0, 2), outcome.Value);
        Assert.Empty(r.Commits);
    }

    [Fact]
    public async Task Another_close_that_finds_a_valid_lease_answers_linking_without_working()
    {
        var r = await LinkRig(link: 2);
        ClosePlanOutcome? second = null;
        var commits = r.Commit;
        r.Commit = request =>
        {
            second ??= r.CloseAsync(entries: 2).GetAwaiter().GetResult();
            return commits(request);
        };

        var first = await r.CloseAsync(entries: 2);

        Assert.Equal("linking", second!.Value!.Phase);
        Assert.Equal(2, r.Commits.Count);
        Assert.Equal("uploading", first.Value!.Phase);
        Assert.Single(r.Activated);
    }

    [Fact]
    public async Task The_phase_stops_when_the_time_budget_is_spent_and_the_next_close_continues()
    {
        var r = await LinkRig(link: 5);
        r.World.Settings = Snapshot.Settings(linkBatchSize: 2, linkTimeBudget: TimeSpan.FromSeconds(10));
        r.Commit = _ =>
        {
            r.World.Clock.Advance(TimeSpan.FromSeconds(6));
            return new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true);
        };

        var first = await r.CloseAsync(entries: 5);
        Assert.Equal(new ClosePlanView("linking", 2, 3), first.Value);
        Assert.Equal(2, r.Commits.Count);

        var second = await r.CloseAsync(entries: 5);
        Assert.Equal(new ClosePlanView("linking", 4, 1), second.Value);

        var third = await r.CloseAsync(entries: 5);
        Assert.Equal("uploading", third.Value!.Phase);
        Assert.Equal(5, r.Commits.Count);
    }

    [Fact]
    public async Task The_reservation_is_extended_once_per_pass_by_the_activity()
    {
        var r = await LinkRig(link: 2);
        var reservation = Guid.NewGuid();
        r.Result = new QuotaReservationResult.Reserved(reservation);

        await r.CloseAsync(entries: 2);

        var (id, expiresAt) = Assert.Single(r.Extended);
        Assert.Equal(reservation, id);
        Assert.Equal(JobWorld.Now + TimeSpan.FromHours(7), expiresAt);
    }

    [Fact]
    public async Task A_released_reservation_ends_the_Run_with_reservation_released_and_nothing_is_linked()
    {
        var r = await LinkRig(link: 2);
        r.Extend = QuotaReservationExtendResult.Released;

        var outcome = await r.CloseAsync(entries: 2);

        Assert.Equal("run_not_active", outcome.Code);
        Assert.Empty(r.Commits);
        Assert.True(r.Run.IsTerminal);
    }

    [Fact]
    public async Task A_crash_between_activating_and_saving_uploading_is_repaired_by_the_repeat()
    {
        var r = await LinkRig(link: 1, upload: 1);
        r.OnActivate = () => throw new InvalidOperationException("crash");

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.CloseAsync(entries: 2));
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);

        r.OnActivate = null;
        var outcome = await r.CloseAsync(entries: 2);

        Assert.Equal(new ClosePlanView("uploading", null, null, 1, 0, new DeletionCounts(0, 0, 0)), outcome.Value);
        Assert.Equal(2, r.Activated.Count);
        Assert.Equal(1, r.Commits.Count(c => true));
        Assert.Equal(RunState.Uploading, r.Run.State);
    }

    [Fact]
    public async Task A_repeated_close_after_uploading_answers_the_same_counts_without_touching_Storage_or_Ingest()
    {
        var r = await LinkRig(link: 1, upload: 1, commit: _ => new CommitVersionResult.BlobUnavailable());
        var first = await r.CloseAsync(entries: 2);
        var calls = (r.Commits.Count, r.Activated.Count, r.Extended.Count, r.Registered.Count);

        var again = await r.CloseAsync(entries: 2);

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(new ClosePlanView("uploading", null, null, 2, 1, new DeletionCounts(0, 0, 0)), again.Value);
        Assert.Equal(calls, (r.Commits.Count, r.Activated.Count, r.Extended.Count, r.Registered.Count));
    }

    // ---- ListPendingUploads ----

    private static async Task<(Rig Rig, ListPendingUploads Use)> ListRig(int uploads)
    {
        var r = await PlanOf(link: 1, upload: uploads, unchanged: 1);
        return (r, new ListPendingUploads(r.World.Support(), r.World.Runs, r.Plan));
    }

    [Fact]
    public async Task Only_the_pending_upload_entries_are_listed_with_their_upload_id()
    {
        var (r, use) = await ListRig(uploads: 3);
        r.Plan.Entries.Single(e => e.RelativePath == "Upload-0").State = EntryState.Uploaded;

        var outcome = await use.ExecuteAsync(r.World.DevicePrincipal, r.Run.Id.Value, null, null, "10.0.0.1", default);

        Assert.True(outcome.IsOk, outcome.Code);
        var items = outcome.Value!.Items;
        Assert.Equal(["Upload-1", "Upload-2"], items.Select(i => i.Path));
        Assert.Equal(["up-1", "up-2"], items.Select(i => i.UploadId));
        Assert.All(items, i => Assert.Equal(("DCIM", MB, new string('a', 64)), (i.Source, i.Size, i.Sha256)));
        Assert.Null(outcome.Value.NextCursor);
    }

    [Fact]
    public async Task The_list_is_paged_by_cursor()
    {
        var (r, use) = await ListRig(uploads: 5);

        var first = await use.ExecuteAsync(r.World.DevicePrincipal, r.Run.Id.Value, null, 2, "10.0.0.1", default);
        var second = await use.ExecuteAsync(r.World.DevicePrincipal, r.Run.Id.Value, first.Value!.NextCursor, 2, "10.0.0.1", default);
        var third = await use.ExecuteAsync(r.World.DevicePrincipal, r.Run.Id.Value, second.Value!.NextCursor, 2, "10.0.0.1", default);

        Assert.Equal(["Upload-0", "Upload-1"], first.Value!.Items.Select(i => i.Path));
        Assert.Equal(["Upload-2", "Upload-3"], second.Value!.Items.Select(i => i.Path));
        Assert.Equal(["Upload-4"], third.Value!.Items.Select(i => i.Path));
        Assert.Null(third.Value.NextCursor);
    }

    [Fact]
    public async Task A_malformed_cursor_is_invalid_cursor_and_an_unknown_Run_is_run_not_found()
    {
        var (r, use) = await ListRig(uploads: 1);

        var bad = await use.ExecuteAsync(r.World.DevicePrincipal, r.Run.Id.Value, "not-a-cursor", null, "10.0.0.1", default);
        var unknown = await use.ExecuteAsync(r.World.DevicePrincipal, Guid.NewGuid(), null, null, "10.0.0.1", default);

        Assert.Equal("invalid_cursor", bad.Code);
        Assert.Equal("run_not_found", unknown.Code);
    }

    // ---- Issue 0120: the deletions of the plan go to the trash in the link phase ----

    private static async Task<Rig> DeletionRig(DeleteMode mode, params string[] paths)
    {
        var r = new Rig();
        await r.InitAsync(mode: mode);
        r.Folder = _ => new FolderResult.Ok(r.SourceNode);
        r.AddDeletions(paths);
        r.Plan.Batches.Clear();
        r.AddBatch(0, paths.Length);
        return r;
    }

    private static BackupRunEntry Deletion(Rig r, string path) => r.Plan.Entries.Single(e => e.Kind == EntryKind.Deletion && e.RelativePath == path);

    [Fact]
    public async Task A_deletion_goes_to_the_trash_as_the_Device_below_its_source_and_the_Run_moves_to_uploading()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "a.jpg");
        var file = Guid.NewGuid();
        r.Lookup = _ => new PathLookup.File(file, new string('b', 64), 1, JobWorld.Now);

        var outcome = await r.CloseAsync(deletions: 1);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Equal([("a.jpg", r.SourceNode)], r.Looked.Distinct());
        var trashed = Assert.Single(r.Trashed);
        Assert.Equal((file, r.SourceNode, r.World.DevicePrincipal), trashed);
        Assert.Equal((EntryState.Deleted, null), (Deletion(r, "a.jpg").State, Deletion(r, "a.jpg").ErrorCode));
        Assert.Empty(r.Plan.Issues);
    }

    [Fact]
    public async Task A_missing_path_or_a_File_already_in_the_trash_is_not_found_and_not_an_issue()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "gone.jpg", "raced.jpg", "trashed.jpg");
        var raced = Guid.NewGuid();
        r.Lookup = path => path == "gone.jpg" ? new PathLookup.Missing() : new PathLookup.File(path == "raced.jpg" ? raced : Guid.NewGuid(), new string('b', 64), 1, JobWorld.Now);
        r.Trash = file => file == raced ? new TrashFileResult.NotFound() : new TrashFileResult.AlreadyInTrash();

        await r.CloseAsync(deletions: 3);

        Assert.All(["gone.jpg", "raced.jpg", "trashed.jpg"], p => Assert.Equal((EntryState.DeletionNotFound, null), (Deletion(r, p).State, Deletion(r, p).ErrorCode)));
        Assert.Empty(r.Plan.Issues);
        Assert.Single(r.Activated);
    }

    [Fact]
    public async Task The_close_reports_what_became_of_the_deletions_and_the_repeat_reports_the_same()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "a.jpg", "gone.jpg");
        r.Lookup = path => path == "gone.jpg" ? new PathLookup.Missing() : new PathLookup.File(Guid.NewGuid(), new string('b', 64), 1, JobWorld.Now);

        var first = await r.CloseAsync(deletions: 2);
        var repeat = await r.CloseAsync(deletions: 2);

        Assert.Equal(new DeletionCounts(1, 0, 1), first.Value!.Deletions);
        Assert.Equal(new DeletionCounts(1, 0, 1), repeat.Value!.Deletions);
    }

    [Theory]
    [InlineData("LookupFolder", "not_a_file")]
    [InlineData("TrashNotAFile", "not_a_file")]
    [InlineData("Outside", "outside_source")]
    public async Task A_deletion_that_cannot_be_applied_is_a_warning_and_the_entry_is_skipped(string kind, string code)
    {
        var r = await DeletionRig(DeleteMode.Propagate, "x");
        if (kind == "LookupFolder") r.Lookup = _ => new PathLookup.NotAFile("Folder");
        r.Trash = _ => kind == "Outside" ? new TrashFileResult.OutsideAncestor() : new TrashFileResult.NotAFile();

        var outcome = await r.CloseAsync(deletions: 1);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Equal((EntryState.Skipped, code), (Deletion(r, "x").State, Deletion(r, "x").ErrorCode));
        var issue = Assert.Single(r.Plan.Issues);
        Assert.Equal((code, IssueSeverity.Warning, "DCIM", "x"), (issue.Code, issue.Severity, issue.SourceName, issue.RelativePath));
        Assert.Equal(kind == "LookupFolder" ? 0 : 1, r.Trashed.Count);
    }

    [Fact]
    public async Task A_denied_deletion_is_an_error_and_the_Run_still_moves_on()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "x");
        r.Trash = _ => new TrashFileResult.Denied();

        var outcome = await r.CloseAsync(deletions: 1);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Equal((EntryState.Failed, "denied"), (Deletion(r, "x").State, Deletion(r, "x").ErrorCode));
        Assert.Equal(IssueSeverity.Error, Assert.Single(r.Plan.Issues).Severity);
    }

    [Fact]
    public async Task A_busy_Storage_leaves_the_deletion_planned_and_the_close_answers_progress_until_the_repeat()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "a", "b");
        r.Trash = _ => new TrashFileResult.Busy();

        var first = await r.CloseAsync(deletions: 2);

        Assert.Equal(new ClosePlanView("linking", 0, 2), first.Value);
        Assert.Empty(r.Activated);
        Assert.Null(r.Run.LinkLeaseUntil);
        Assert.All(r.Plan.Entries, e => Assert.Equal(EntryState.Planned, e.State));
        Assert.Equal(2, r.Trashed.Count);

        r.Trash = _ => new TrashFileResult.Trashed(Guid.NewGuid(), 1);
        var second = await r.CloseAsync(deletions: 2);

        Assert.Equal("uploading", second.Value!.Phase);
        Assert.All(r.Plan.Entries, e => Assert.Equal(EntryState.Deleted, e.State));
        Assert.Single(r.Activated);
    }

    [Theory]
    [InlineData("job-keep")]
    [InlineData("snapshot-keep")]
    public async Task When_the_snapshot_or_the_current_Job_is_keep_nothing_is_deleted_and_the_entries_are_ignored(string which)
    {
        var r = await DeletionRig(which == "job-keep" ? DeleteMode.Propagate : DeleteMode.Keep, "a", "b");
        if (which == "job-keep") r.World.Jobs.Stored.Single().ChangeDeleteMode(new DeviceCloud.Backup.Domain.UserId(r.World.Owner), DeleteMode.Keep, JobWorld.Now);
        else r.World.Jobs.Stored.Single().ChangeDeleteMode(new DeviceCloud.Backup.Domain.UserId(r.World.Owner), DeleteMode.Propagate, JobWorld.Now);

        var outcome = await r.CloseAsync(deletions: 2);

        Assert.Equal("uploading", outcome.Value!.Phase);
        Assert.Empty(r.Looked);
        Assert.Empty(r.Trashed);
        Assert.All(r.Plan.Entries, e => Assert.Equal(("ignored_keep_mode", EntryState.Unchanged), (e.ErrorCode, e.State)));
        Assert.Empty(r.Plan.Issues);
    }

    [Fact]
    public async Task A_denied_source_folder_fails_its_deletions_without_trashing()
    {
        var r = await DeletionRig(DeleteMode.Propagate, "x");
        r.Folder = _ => new FolderResult.Denied();

        await r.CloseAsync(deletions: 1);

        Assert.Empty(r.Trashed);
        Assert.Equal((EntryState.Failed, "denied"), (Deletion(r, "x").State, Deletion(r, "x").ErrorCode));
    }

    // Issue 0121 (Q75): a massive deletion is retained instead of applied.
    private static async Task<Rig> MassiveRig(int deletions = 30)
    {
        var paths = Enumerable.Range(0, deletions).Select(i => $"p{i}.jpg").ToArray();
        var r = await DeletionRig(DeleteMode.Propagate, paths);
        r.Active = 100; // 30 of 100 is above 20 percent in a source with at least 50 Files.
        return r;
    }

    [Fact]
    public async Task A_massive_deletion_is_retained_once_even_if_the_close_is_repeated()
    {
        var r = await MassiveRig();

        var first = await r.CloseAsync(deletions: 30);
        var second = await r.CloseAsync(deletions: 30);

        Assert.True(first.IsOk, first.Code);
        Assert.True(second.IsOk, second.Code);
        Assert.Equal(new DeletionCounts(0, 30, 0), first.Value!.Deletions);
        Assert.Equal(new DeletionCounts(0, 30, 0), second.Value!.Deletions);
        var pending = Assert.Single(r.Pendings.Stored);
        Assert.Equal((PendingDeletionState.Pending, 30), (pending.State, pending.FileCount));
        Assert.Equal(30, r.Pendings.Items[pending.Id].Count);
        Assert.Empty(r.Trashed);
        Assert.All(r.Plan.Entries.Where(e => e.Kind == EntryKind.Deletion), e => Assert.Equal(EntryState.PendingConfirmation, e.State));
        Assert.Equal(JobWorld.Now.AddDays(14), pending.ExpiresAt);
        var published = Assert.Single(r.World.Events.Published.OfType<MassDeletionPendingConfirmation>());
        Assert.Equal((pending.Id.Value, 30), (published.PendingDeletionId, published.FileCount));
        Assert.Single(r.World.Audit.Records, a => a.Action == BackupAuditActions.DeletionPending);
    }

    // Issue 0138: a close started before the limit is edited ends with the values it started with.
    [Fact]
    public async Task A_close_uses_the_mass_deletion_limits_it_read_when_it_started()
    {
        var r = await MassiveRig(deletions: 15); // 15 of 100 is under 20 percent and under 100 Files.
        r.World.Settings = new EditedAfterFirstRead(new(), new() { MassDeletionMaxPercent = 10 });

        var outcome = await r.CloseAsync(deletions: 15);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Empty(r.Pendings.Stored);
    }

    private sealed class EditedAfterFirstRead(BackupSettingsSnapshot first, BackupSettingsSnapshot later) : IBackupSettings
    {
        private int _reads;

        public BackupSettingsSnapshot Current => _reads++ == 0 ? first : later;
    }

    [Fact]
    public async Task A_small_deletion_is_applied_and_retains_nothing()
    {
        var r = await MassiveRig(deletions: 5);

        await r.CloseAsync(deletions: 5);

        Assert.Empty(r.Pendings.Stored);
        Assert.Equal(5, r.Trashed.Count);
    }

    [Fact]
    public async Task A_newer_massive_Run_supersedes_the_Pending_decision_of_the_Job()
    {
        var r = await MassiveRig();
        var previous = new PendingDeletion
        {
            Id = PendingDeletionId.New(), JobId = r.Run.JobId, RunId = BackupRunId.New(), DeviceId = r.Run.DeviceId, UserId = r.Run.UserId,
            State = PendingDeletionState.Pending, FileCount = 40, CreatedAt = JobWorld.Now.AddDays(-2), ExpiresAt = JobWorld.Now.AddDays(12),
        };
        r.Pendings.Stored.Add(previous);

        await r.CloseAsync(deletions: 30);

        Assert.Equal(PendingDeletionState.Superseded, previous.State);
        Assert.Equal(JobWorld.Now, previous.DecidedAt);
        var current = Assert.Single(r.Pendings.Stored, p => p.State == PendingDeletionState.Pending);
        Assert.Equal(r.Run.Id, current.RunId);
    }
}
