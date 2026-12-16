using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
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

        public async Task InitAsync(int declaredBatches = 1)
        {
            var job = await World.StoredJobAsync();
            Run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, JobWorld.Now.AddMinutes(-5));
            World.Runs.Stored.Add(Run);
            for (var i = 0; i < declaredBatches; i++) AddBatch(0, 0);
        }

        public void AddBatch(int entries, int deletions) =>
            Plan.Batches.Add(new BackupRunBatch { RunId = Run.Id, BatchId = new BatchId(Guid.NewGuid()), EntryCount = entries, DeletionCount = deletions, ReceivedAt = JobWorld.Now });

        public void AddEntries(EntryClassification c, int count, long size)
        {
            for (var i = 0; i < count; i++)
                Plan.Entries.Add(new BackupRunEntry
                {
                    RunId = Run.Id, EntryId = new EntryId(Guid.NewGuid()), Seq = Plan.Entries.Count + 1, BatchId = Plan.Batches[0].BatchId, Kind = EntryKind.File,
                    SourceName = "DCIM", RelativePath = $"{c}-{i}", NormalizedKey = new NormalizedKey($"{c}-{i}"), Size = size, Classification = c,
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
            return new ClosePlan(World.Support(), World.Runs, Plan, new InlineUnitOfWork(), ingestion, World.Terminator());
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
        Assert.Equal("linking", outcome.Value!.Phase);
        Assert.Equal(0, r.ReserveCalls);
        Assert.Equal(PlanPhase.Linking, r.Run.PlanPhase);
        Assert.Null(r.Run.QuotaReservationId);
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
}
