using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0060 (storage.md 6.8, 6.4, 6.14 N5), application layer (ADR-0017): the retention pass with fakes of every port.</summary>
public class RunRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _log = [];
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly CountingUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly LoggingEvents _events;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _root;
    private readonly Guid _lucia = Guid.NewGuid();
    private int _blobSeed;

    public RunRetentionTests()
    {
        _events = new LoggingEvents(_log);
        _uow.Log = _log;
        _nodes.Log = _log;
        _versions.Log = _log;
        _blobs.Log = _log;
        _counters.Log = _log;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _space = space;
        _root = root;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _versions.SelfAndAncestors = node => [node, _root.Id];
    }

    private RunRetention Sut(int batchSize = 200) =>
        new(_nodes, _spaces, _versions, _versions, _blobs, _counters, _userQuotas, _uow, _audit, _events, _time) { BatchSize = batchSize };

    private Node AddFile(string name, Node? parent = null)
    {
        var file = Node.CreateChild(NodeId.New(), NodeKind.File, NodeName.Create(name), parent ?? _root, [], 20, null, Now);
        _nodes.Nodes[file.Id] = file;
        return file;
    }

    private Node AddFolder(string name)
    {
        var folder = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create(name), _root, [], 20, null, Now);
        _nodes.Nodes[folder.Id] = folder;
        return folder;
    }

    /// <summary>The current Version (uploaded <paramref name="currentAge"/> ago) and <paramref name="nonCurrent"/> older ones of 10 bytes each, superseded one hour after their own upload, the oldest first.</summary>
    private List<FileVersion> AddVersions(Node file, int nonCurrent, TimeSpan? currentAge = null, TimeSpan? supersededAgo = null, long size = 10)
    {
        var all = new List<FileVersion>();
        for (var i = 0; i < nonCurrent; i++)
        {
            var uploaded = Now - TimeSpan.FromDays(30) + TimeSpan.FromMinutes(i);
            var superseded = supersededAgo is { } ago ? Now - ago : uploaded.AddMinutes(1);
            all.Add(Version(file, uploaded, size, current: false, superseded));
        }
        all.Add(Version(file, Now - (currentAge ?? TimeSpan.FromHours(1)), size, current: true, null));
        _versions.All.AddRange(all);
        _counters.Used[UsageScope.ForSpace(_space.Id)] = SpaceUsed + all.Sum(v => v.Size);
        _counters.Used[UsageScope.ForUser(new UserId(_lucia))] = UserUsed + all.Sum(v => v.Size);
        return all;
    }

    private FileVersion Version(Node file, DateTimeOffset mtime, long size, bool current, DateTimeOffset? supersededAt)
    {
        var hash = new BlobHash((++_blobSeed).ToString("x").PadLeft(64, '0'));
        _blobs.Rows[hash] = new BlobRecord(hash, size, Now, Now, 1, BlobState.Present, null, null);
        return new FileVersion(FileVersionId.New(), file.Id, hash, size, mtime, mtime.AddMinutes(1), PrincipalRef.ForUser(new UserId(_lucia)), null, current, supersededAt);
    }

    private long SpaceUsed => _counters.Used.GetValueOrDefault(UsageScope.ForSpace(_space.Id));
    private long UserUsed => _counters.Used.GetValueOrDefault(UsageScope.ForUser(new UserId(_lucia)));

    private void Trash(Node node) =>
        _nodes.Nodes[node.Id] = Node.Rehydrate(node.Id, node.SpaceId, node.ParentId, node.Kind, node.Name, node.DeviceId, NodeState.Trashed, Now, PrincipalRef.ForUser(new UserId(_lucia)), node.Id, null, node.CreatedAt, node.UpdatedAt);

    // Escenario: retención por número de Versiones
    [Fact]
    public async Task Count_retention_keeps_the_current_and_the_newest_ten_and_discounts_the_usage()
    {
        var file = AddFile("doc.txt");
        var all = AddVersions(file, 13);
        var before = SpaceUsed;

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        var remaining = _versions.All.Where(v => v.NodeId == file.Id).ToList();
        Assert.Equal(11, remaining.Count);
        Assert.Single(remaining, v => v.IsCurrent);
        Assert.Equal(all.Where(v => !v.IsCurrent).OrderByDescending(v => v.SourceMTime).Take(10).Select(v => v.Id.Value).Order(), remaining.Where(v => !v.IsCurrent).Select(v => v.Id.Value).Order());
        Assert.Equal((3, 1, 30L), (result.VersionsPurged, result.FilesAffected, result.BytesFreed));
        Assert.Equal(before - 30, SpaceUsed);
        Assert.Equal(before - 30, UserUsed);
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.RetentionApplied);
        Assert.Equal(AuditPrincipalType.System, record.Principal.Type);
        Assert.Equal("3", record.Details["purged"]);
        Assert.Equal(3, _events.Purged.Count);
        Assert.All(_events.Purged, e => Assert.Equal((FilePurgeReason.Retention, false, file.Id.Value, _root.Id.Value), (e.Reason, e.WasCurrent, e.NodeId, Assert.Single(e.AncestorIds))));
    }

    // Revision 0068: un lote con Archivos de un Espacio que se elimina no pierde los de los demas Espacios
    [Fact]
    public async Task A_batch_that_hits_a_Space_being_deleted_still_purges_the_Files_of_the_active_Spaces()
    {
        var kept = AddFile("kept.txt");
        AddVersions(kept, 13);
        var (other, otherRoot) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Borrado"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _spaces.Spaces[other.Id] = other;
        _spaces.Roots[other.Id] = otherRoot;
        _nodes.Nodes[otherRoot.Id] = otherRoot;
        var inDeleted = Node.CreateChild(NodeId.New(), NodeKind.File, NodeName.Create("gone.txt"), otherRoot, [], 20, null, Now);
        _nodes.Nodes[inDeleted.Id] = inDeleted;
        AddVersions(inDeleted, 13);
        _nodes.AfterLock = locked =>
            locked.Any(n => n.SpaceId == other.Id)
                ? throw new StorageDomainException(StorageErrorCodes.SpaceDeleting, "The Space is being deleted.")
                : locked;

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.FailedBatches);
        Assert.Equal(3, result.VersionsPurged);
        Assert.Equal(11, _versions.All.Count(v => v.NodeId == kept.Id));
        Assert.Equal(14, _versions.All.Count(v => v.NodeId == inDeleted.Id));
    }

    // Escenario: retención por antigüedad
    [Fact]
    public async Task Age_retention_purges_the_version_superseded_91_days_ago_and_never_the_old_current()
    {
        var file = AddFile("doc.txt");
        var all = AddVersions(file, 1, currentAge: TimeSpan.FromDays(400), supersededAgo: TimeSpan.FromDays(91));

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, result.VersionsPurged);
        var remaining = Assert.Single(_versions.All);
        Assert.Equal(all.Single(v => v.IsCurrent).Id, remaining.Id);
    }

    [Fact]
    public async Task A_version_superseded_89_days_ago_is_kept()
    {
        var file = AddFile("doc.txt");
        AddVersions(file, 1, supersededAgo: TimeSpan.FromDays(89));

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.VersionsPurged);
        Assert.Equal(2, _versions.All.Count);
    }

    // Escenario: Carpeta con versionado desactivado
    [Fact]
    public async Task A_folder_with_versioning_off_leaves_only_the_current_version_of_its_files()
    {
        var folder = AddFolder("Fotos");
        var file = AddFile("a.jpg", folder);
        AddVersions(file, 3);
        _versions.Overrides[folder.Id] = VersioningPolicy.Create(false, null, null);
        _versions.SelfAndAncestors = node => node == file.Id ? [node, folder.Id, _root.Id] : [node, _root.Id];

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(3, result.VersionsPurged);
        Assert.True(Assert.Single(_versions.All).IsCurrent);
    }

    // Escenario: un File en la papelera no se purga
    [Fact]
    public async Task A_trashed_file_keeps_its_versions()
    {
        var file = AddFile("doc.txt");
        AddVersions(file, 15);
        Trash(file);
        _versions.FileIsActive = id => _nodes.Nodes[id].State == NodeState.Active;

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.VersionsPurged);
        Assert.Equal(16, _versions.All.Count);
        Assert.Empty(_events.Purged);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.RetentionApplied);
    }

    [Fact]
    public async Task A_file_trashed_between_the_hint_and_the_lock_is_skipped()
    {
        var file = AddFile("doc.txt");
        AddVersions(file, 13);
        _nodes.AfterLock = locked => locked.Select(n => { Trash(n); return _nodes.Nodes[n.Id]; }).ToList();

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.VersionsPurged);
        Assert.Equal(14, _versions.All.Count);
    }

    [Fact]
    public async Task Nothing_is_purged_when_the_hint_was_stale_and_the_policy_keeps_everything()
    {
        var file = AddFile("doc.txt");
        AddVersions(file, 3);
        // The hint lists versions of a File that, once locked, no longer qualify (a restore made the old ones the newest, for instance).
        _versions.SpacePolicy = VersioningPolicy.Create(false, null, null);

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, result.VersionsPurged);
        Assert.Equal(4, _versions.All.Count);
        Assert.Empty(_events.Purged);
    }

    // N5 de 6.14: solo se descuenta lo que esta llamada borró de verdad
    [Fact]
    public async Task A_version_deleted_by_someone_else_in_the_meantime_is_not_discounted_twice()
    {
        var file = AddFile("doc.txt");
        var all = AddVersions(file, 12);
        var oldest = all.Where(v => !v.IsCurrent).OrderBy(v => v.SourceMTime).First();
        var before = SpaceUsed;
        _versions.BeforeTryDelete = id =>
        {
            if (id == oldest.Id)
                _versions.All.RemoveAll(v => v.Id == id);
        };

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, result.VersionsPurged);
        Assert.Equal(before - 10, SpaceUsed);
        Assert.Equal(before - 10, UserUsed);
        Assert.Single(_events.Purged);
        Assert.Equal(1, _log.Count(l => l == "blob:ref-"));
    }

    [Fact]
    public async Task The_work_is_split_in_batches_of_versions_each_in_its_own_transaction()
    {
        for (var i = 0; i < 5; i++)
            AddVersions(AddFile($"f{i}.txt"), 11);

        var result = await Sut(batchSize: 2).ExecuteAsync(CancellationToken.None);

        Assert.Equal(5, result.VersionsPurged);
        Assert.Equal(3, result.Batches);
        Assert.Equal(3, _uow.Executions);
        Assert.Equal(0, result.FailedBatches);
    }

    [Fact]
    public async Task A_failing_batch_does_not_stop_the_pass()
    {
        for (var i = 0; i < 4; i++)
            AddVersions(AddFile($"f{i}.txt"), 11);
        _uow.FailExecution = 1;

        var result = await Sut(batchSize: 2).ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, result.FailedBatches);
        Assert.Equal(2, result.VersionsPurged);
        Assert.Equal(2, _events.Purged.Count);
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.RetentionApplied);
        Assert.Equal("1", record.Details["failedBatches"]);
    }

    [Fact]
    public async Task Events_go_after_the_commit_and_the_locks_follow_the_global_order()
    {
        var file = AddFile("doc.txt");
        AddVersions(file, 11);
        _log.Clear();

        await Sut().ExecuteAsync(CancellationToken.None);

        var node = _log.FindIndex(l => l.StartsWith("node:Update:", StringComparison.Ordinal));
        var blob = _log.FindIndex(l => l.StartsWith("blob:lock:", StringComparison.Ordinal));
        var counter = _log.FindIndex(l => l.StartsWith("counter:", StringComparison.Ordinal));
        var commit = _log.IndexOf("uow:commit");
        var published = _log.FindIndex(l => l.StartsWith("event:FileVersionPurged", StringComparison.Ordinal));
        Assert.InRange(node, 0, blob - 1);
        Assert.InRange(blob, node, counter - 1);
        Assert.InRange(counter, blob, commit - 1);
        Assert.InRange(published, commit + 1, int.MaxValue);
    }

    [Fact]
    public async Task An_empty_pass_leaves_no_audit()
    {
        AddVersions(AddFile("doc.txt"), 2);

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(new RetentionResult(0, 0, 0, 0, 0), result);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_second_pass_is_idempotent()
    {
        AddVersions(AddFile("doc.txt"), 13);
        await Sut().ExecuteAsync(CancellationToken.None);
        var used = SpaceUsed;

        var second = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, second.VersionsPurged);
        Assert.Equal(used, SpaceUsed);
    }

    [Fact]
    public async Task Cancellation_before_the_first_batch_returns_an_empty_interrupted_result()
    {
        AddVersions(AddFile("doc.txt"), 13);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await Sut().ExecuteAsync(cts.Token);

        Assert.Equal(("cancelled", 0), (result.Interruption, result.VersionsPurged));
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Cancelling_between_batches_keeps_what_was_committed_its_audit_its_events_and_its_stats()
    {
        for (var i = 0; i < 4; i++)
            AddVersions(AddFile($"f{i}.txt"), 11);
        using var cts = new CancellationTokenSource();
        _uow.AfterCommit = n =>
        {
            if (n == 2)
                cts.Cancel();
        };

        var result = await Sut(batchSize: 1).ExecuteAsync(cts.Token);

        Assert.Equal("cancelled", result.Interruption);
        Assert.Equal((2, 2), (result.VersionsPurged, result.Batches));
        Assert.Equal(2, _events.Purged.Count);
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.RetentionApplied);
        Assert.Equal("2", record.Details["purged"]);
        Assert.Equal(AuditOutcome.Failed, record.Outcome);
    }

    [Fact]
    public async Task An_unexpected_failure_after_committed_batches_keeps_the_audit_and_the_partial_result()
    {
        for (var i = 0; i < 4; i++)
            AddVersions(AddFile($"f{i}.txt"), 11);
        _versions.FailListFromCall = 3;

        var result = await Sut(batchSize: 1).ExecuteAsync(CancellationToken.None);

        Assert.Equal(("unexpected", 2), (result.Interruption, result.VersionsPurged));
        Assert.IsType<InvalidOperationException>(result.Error);
        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.RetentionApplied);
    }

    [Fact]
    public async Task Small_batches_still_purge_every_candidate_of_every_file()
    {
        var files = Enumerable.Range(0, 7).Select(i => AddFile($"f{i}.txt")).ToList();
        foreach (var file in files)
            AddVersions(file, 14); // 4 purgeable each
        var before = SpaceUsed;

        var result = await Sut(batchSize: 2).ExecuteAsync(CancellationToken.None);

        Assert.Equal(28, result.VersionsPurged);
        Assert.Equal(0, result.FailedBatches);
        Assert.All(files, f => Assert.Equal(11, _versions.All.Count(v => v.NodeId == f.Id)));
        Assert.Equal(before - 280, SpaceUsed);
        Assert.Equal(0, (await Sut(batchSize: 2).ExecuteAsync(CancellationToken.None)).VersionsPurged);
    }

    [Fact]
    public async Task Several_files_and_blobs_are_locked_once_per_level_and_the_Space_counter_goes_before_the_users()
    {
        var other = new Guid("00000000-0000-0000-0000-00000000000f");
        var files = Enumerable.Range(0, 3).Select(i => AddFile($"f{i}.txt")).ToList();
        foreach (var file in files)
            AddVersions(file, 12);
        // A second uploader, whose Id sorts before the first one, so the users must come out sorted.
        var extra = _versions.All.Where(v => !v.IsCurrent).Take(1).Single();
        _versions.All[_versions.All.IndexOf(extra)] = new FileVersion(extra.Id, extra.NodeId, extra.BlobHash, extra.Size, extra.SourceMTime, extra.UploadedAt,
            PrincipalRef.ForUser(new UserId(other)), null, false, extra.SupersededAt);
        _counters.Used[UsageScope.ForUser(new UserId(other))] = 10;
        _log.Clear();

        await Sut().ExecuteAsync(CancellationToken.None);

        // The ports order what they lock (the integration test of the real adapters proves it): the use case asks once per level, for the whole batch.
        Assert.Equal(3, _log.Count(l => l.StartsWith("node:Update:", StringComparison.Ordinal)));
        Assert.Single(_log, l => l.StartsWith("blob:lock:", StringComparison.Ordinal));
        Assert.True(_log.FindIndex(l => l.StartsWith("blob:lock:", StringComparison.Ordinal)) > _log.FindLastIndex(l => l.StartsWith("node:Update:", StringComparison.Ordinal)));
        var counters = _log.Where(l => l.StartsWith("counter:", StringComparison.Ordinal)).ToList();
        var firstUser = counters.FindIndex(c => c.Contains("User", StringComparison.Ordinal));
        var lastSpace = counters.FindLastIndex(c => c.Contains("Space", StringComparison.Ordinal));
        Assert.True(lastSpace >= 0 && firstUser > lastSpace, string.Join(" | ", counters));
    }

    private sealed class CountingUnitOfWork : IStorageUnitOfWork
    {
        public List<string> Log { get; set; } = [];
        public int Executions { get; private set; }

        /// <summary>Runs after each commit with its (1-based) number.</summary>
        public Action<int>? AfterCommit { get; set; }

        /// <summary>The (1-based) execution that throws, 0 for none.</summary>
        public int FailExecution { get; set; }

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            Executions++;
            if (Executions == FailExecution)
                throw new InvalidOperationException("boom");
            var result = await work(ct);
            Log.Add("uow:commit");
            AfterCommit?.Invoke(Executions);
            return result;
        }

        public Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    }

    private sealed class LoggingEvents(List<string> log) : IStorageEventPublisher
    {
        public List<FileVersionPurged> Purged { get; } = [];

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            log.Add($"event:{@event.GetType().Name}");
            if (@event is FileVersionPurged purged)
                Purged.Add(purged);
            return Task.CompletedTask;
        }
    }
}
