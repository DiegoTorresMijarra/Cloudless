using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.PendingDeletions;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0121, application layer (ADR-0017): confirm, reject and expire a retained mass deletion over fakes.</summary>
public sealed class PendingDeletionUseCaseTests
{
    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public MemoryPendings Pendings { get; } = new();
        public MemoryPlan Plan { get; } = new();
        public BackupRun Run { get; private set; } = null!;
        public PendingDeletion Pending { get; private set; } = null!;
        public List<Guid> Nodes { get; } = [];
        public Func<Guid, TrashFileResult> Trash { get; set; } = _ => new TrashFileResult.Trashed(Guid.NewGuid(), 1);
        public List<Guid> Trashed { get; } = [];

        public async Task InitAsync(int files = 3)
        {
            var job = await World.StoredJobAsync(mode: DeleteMode.Propagate);
            Run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, JobWorld.Now.AddDays(-1));
            World.Runs.Stored.Add(Run);
            Pending = new PendingDeletion
            {
                Id = PendingDeletionId.New(), JobId = job.Id, RunId = Run.Id, DeviceId = Run.DeviceId, UserId = new DomainUserId(World.Owner),
                State = PendingDeletionState.Pending, FileCount = files, CreatedAt = JobWorld.Now.AddDays(-1), ExpiresAt = JobWorld.Now.AddDays(13),
            };
            var items = new List<PendingDeletionItem>();
            for (var i = 0; i < files; i++)
            {
                Nodes.Add(Guid.NewGuid());
                items.Add(new PendingDeletionItem { PendingDeletionId = Pending.Id, Seq = i, NodeId = new NodeId(Nodes[i]), SourceName = "DCIM", RelativePath = $"f{i}.jpg" });
            }
            await Pendings.AddAsync(Pending, items, default);
        }

        public ConfirmPendingDeletion Confirm()
        {
            var (ingestion, g) = Fake<IStorageIngestion>.Create();
            g.Members[nameof(IStorageIngestion.EnsureFolderPathAsync)] = _ => new FolderResult.Ok(SourceNode);
            g.Members[nameof(IStorageIngestion.TrashFileUnderAsync)] = a =>
            {
                Trashed.Add((Guid)a[1]!);
                return Trash((Guid)a[1]!);
            };
            return new ConfirmPendingDeletion(World.Support(), Pendings, World.Runs, Plan, ingestion, new InlineUnitOfWork());
        }

        public Guid SourceNode { get; } = Guid.NewGuid();
        public RejectPendingDeletion Reject() => new(World.Support(), Pendings, World.Runs, new InlineUnitOfWork());
        public ExpirePendingDeletions Expire() => new(World.Support(), Pendings, World.Runs, new InlineUnitOfWork());
        public QueryPendingDeletions Query() => new(World.Support(), World.Jobs, Pendings);
    }

    private static async Task<Rig> NewRig(int files = 3)
    {
        var r = new Rig();
        await r.InitAsync(files);
        return r;
    }

    [Fact]
    public async Task Confirm_skips_the_Nodes_seen_by_a_later_Run_and_the_ones_that_are_not_active_Files()
    {
        var r = await NewRig(4);
        r.Plan.Seen.Add(new NodeId(r.Nodes[0]));
        r.Trash = id => id == r.Nodes[1] ? new TrashFileResult.NotAFile() : id == r.Nodes[2] ? new TrashFileResult.AlreadyInTrash() : new TrashFileResult.Trashed(Guid.NewGuid(), 1);

        var outcome = await r.Confirm().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, true, "10.0.0.1", default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(1, outcome.Value!.Trashed);
        Assert.Equal(new[] { (r.Nodes[1], "not_a_file"), (r.Nodes[0], "seen_by_later_run") }.OrderBy(x => x.Item1), outcome.Value.Skipped.Select(x => (x.NodeId, x.Reason)).OrderBy(x => x.Item1));
        Assert.DoesNotContain(r.Nodes[0], r.Trashed);
        Assert.Equal(PendingDeletionState.Confirmed, r.Pending.State);
        Assert.Single(r.World.Audit.Records, a => a.Action == BackupAuditActions.DeletionConfirmed);
    }

    [Fact]
    public async Task Confirm_without_the_confirmation_flag_changes_nothing_and_a_second_confirm_is_not_pending()
    {
        var r = await NewRig();

        var without = await r.Confirm().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, false, null, default);
        Assert.Equal("confirmation_required", without.Code);
        Assert.Equal(PendingDeletionState.Pending, r.Pending.State);

        Assert.True((await r.Confirm().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, true, null, default)).IsOk);
        var again = await r.Confirm().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, true, null, default);
        Assert.Equal("pending_deletion_not_pending", again.Code);
        Assert.Equal(3, r.Trashed.Count);
    }

    [Fact]
    public async Task Only_the_owner_can_confirm_and_anyone_else_gets_not_found()
    {
        var r = await NewRig();
        var other = r.World.Pwa with { UserId = Guid.NewGuid() };

        var outcome = await r.Confirm().ExecuteAsync(other, r.Pending.Id.Value, true, null, default);

        Assert.Equal("pending_deletion_not_found", outcome.Code);
        Assert.Empty(r.Trashed);
        Assert.Equal(PendingDeletionState.Pending, r.Pending.State);
    }

    [Fact]
    public async Task A_session_that_is_not_the_PWA_cannot_confirm_or_reject_even_for_its_own_decision()
    {
        var r = await NewRig();
        var oauth = r.World.Pwa with { SessionKind = SessionKind.OAuthClient };

        var confirm = await r.Confirm().ExecuteAsync(oauth, r.Pending.Id.Value, true, null, default);
        var reject = await r.Reject().ExecuteAsync(oauth, r.Pending.Id.Value, null, default);

        Assert.Equal(("interactive_session_required", "interactive_session_required"), (confirm.Code, reject.Code));
        Assert.Empty(r.Trashed);
        Assert.Equal(PendingDeletionState.Pending, r.Pending.State);
    }

    [Fact]
    public async Task A_session_that_is_not_the_PWA_cannot_list_the_pending_decisions_of_its_own_Job()
    {
        var r = await NewRig();
        var oauth = r.World.Pwa with { SessionKind = SessionKind.OAuthClient };

        var outcome = await r.Query().ListAsync(oauth, r.Pending.JobId.Value, null, default);

        Assert.Equal("interactive_session_required", outcome.Code);
    }

    [Fact]
    public async Task Reject_discards_the_decision_without_touching_the_Nodes()
    {
        var r = await NewRig();

        var outcome = await r.Reject().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal((PendingDeletionState.Rejected, JobWorld.Now), (r.Pending.State, r.Pending.DecidedAt));
        Assert.Empty(r.Trashed);
        Assert.Single(r.World.Audit.Records, a => a.Action == BackupAuditActions.DeletionRejected);
        Assert.Equal("pending_deletion_not_pending", (await r.Reject().ExecuteAsync(r.World.Pwa, r.Pending.Id.Value, null, default)).Code);
    }

    [Fact]
    public async Task Expire_marks_only_the_decisions_past_their_expiry_and_keeps_the_Nodes()
    {
        var r = await NewRig();
        Assert.Equal(0, await r.Expire().ExecuteAsync(default));
        Assert.Equal(PendingDeletionState.Pending, r.Pending.State);

        r.World.Clock.Advance(TimeSpan.FromDays(13));
        Assert.Equal(1, await r.Expire().ExecuteAsync(default));

        Assert.Equal(PendingDeletionState.Expired, r.Pending.State);
        Assert.Equal(r.World.Clock.GetUtcNow(), r.Pending.DecidedAt);
        Assert.Empty(r.Trashed);
        Assert.Single(r.World.Audit.Records, a => a.Action == BackupAuditActions.DeletionExpired);
        Assert.Equal(0, await r.Expire().ExecuteAsync(default));
    }
}
