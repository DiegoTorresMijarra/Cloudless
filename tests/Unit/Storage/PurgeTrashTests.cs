using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0062 (storage.md 6.7, 6.4, 6.14 N1 and N5), application layer (ADR-0017): empty the trash, purge a trash root and purge the expired ones, with fakes of every port.</summary>
public class PurgeTrashTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly List<string> _log = [];
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _root;
    private readonly Guid _lucia = Guid.NewGuid();
    private readonly CurrentPrincipal _principal;
    private int _blobSeed;

    public PurgeTrashTests()
    {
        _principal = new(PrincipalType.User, _lucia, _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        _nodes.Log = _log;
        _blobs.Log = _log;
        _counters.Log = _log;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        (_space, _root) = (space, root);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _nodes.PurgeVersionsOf = PurgeVersionsOf;
    }

    private PurgeTrash Sut(int batchSize = 500) =>
        new(_nodes, _spaces, _versions, _versions, _blobs, _counters, _userQuotas, new FakeUnitOfWork(), new FixedStorageSettings(), new NodeAccessGuard(_authorization, _audit, _time), _audit, _events, _time)
        { BatchSize = batchSize };

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, [], 20, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    /// <summary>A File with <paramref name="versions"/> Versions of 10 bytes (the last one current), their Blobs, references and usage.</summary>
    private Node AddFile(Node parent, string name, int versions = 1)
    {
        var file = Add(parent, name, NodeKind.File);
        for (var i = 0; i < versions; i++)
        {
            var hash = new BlobHash((++_blobSeed).ToString("x").PadLeft(64, '0'));
            _blobs.Rows[hash] = new BlobRecord(hash, 10, Now, Now, 1, BlobState.Present, null, null);
            var current = i == versions - 1;
            _versions.All.Add(new FileVersion(FileVersionId.New(), file.Id, hash, 10, Now.AddMinutes(i), Now.AddMinutes(i), PrincipalRef.ForUser(new UserId(_lucia)), null, current,
                current ? null : Now.AddMinutes(i + 1)));
            _counters.Used[UsageScope.ForSpace(_space.Id)] = SpaceUsed + 10;
            _counters.Used[UsageScope.ForUser(new UserId(_lucia))] = UserUsed + 10;
        }
        return file;
    }

    private long SpaceUsed => _counters.Used.GetValueOrDefault(UsageScope.ForSpace(_space.Id));
    private long UserUsed => _counters.Used.GetValueOrDefault(UsageScope.ForUser(new UserId(_lucia)));

    /// <summary>What the repository does inside the batch: delete the Versions of its Nodes and report them with the data the events need.</summary>
    private IReadOnlyList<PurgedVersion> PurgeVersionsOf(IReadOnlyCollection<NodeId> ids)
    {
        var gone = _versions.All.Where(v => ids.Contains(v.NodeId)).ToList();
        var result = gone.Select(v => new PurgedVersion(v.Id, v.NodeId, v.BlobHash, v.Size, new UserId(_lucia), _nodes.Nodes[v.NodeId].Name.Value,
            _nodes.GetAncestorsAsync(v.NodeId, default).Result.Where(a => a.Depth > 0).Select(a => a.Node.Id.Value).ToList(), v.IsCurrent)).ToList();
        _versions.All.RemoveAll(v => ids.Contains(v.NodeId));
        return result;
    }

    /// <summary>Sends the Node and everything active below it to the trash, as <c>NodeTrash</c> would.</summary>
    private void Trash(Node root, TimeSpan? ago = null, bool purgeStarted = false)
    {
        var at = Now - (ago ?? TimeSpan.FromDays(1));
        foreach (var node in _nodes.Nodes.Values.ToList())
        {
            if (node.State != NodeState.Active || !_nodes.GetAncestorsAsync(node.Id, default).Result.Any(a => a.Node.Id == root.Id)) continue;
            node.Trash(PrincipalRef.ForUser(new UserId(_lucia)), root.Id, at);
        }
        if (purgeStarted)
        {
            var r = _nodes.Nodes[root.Id];
            _nodes.Nodes[root.Id] = Node.Rehydrate(r.Id, r.SpaceId, r.ParentId, r.Kind, r.Name, r.DeviceId, r.State, r.TrashedAt, r.TrashedBy, r.TrashRootId, Now, r.CreatedAt, r.UpdatedAt);
        }
    }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    private (Node Fotos, Node Year, Node A, Node B) FotosWithTwoFiles(int versionsOfA = 2)
    {
        var fotos = Add(_root, "Fotos");
        var year = Add(fotos, "2026");
        return (fotos, year, AddFile(year, "a.jpg", versionsOfA), AddFile(year, "b.jpg"));
    }

    // Escenario: vaciar la papelera de un Nodo (purga manual)
    [Fact]
    public async Task Purging_a_trash_root_deletes_the_subtree_its_versions_and_discounts_the_usage()
    {
        var (fotos, year, a, b) = FotosWithTwoFiles();
        Trash(fotos);

        await Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, "10.0.0.1", default);

        Assert.DoesNotContain(_nodes.Nodes.Keys, id => new[] { fotos.Id, year.Id, a.Id, b.Id }.Contains(id));
        Assert.True(_nodes.Nodes.ContainsKey(_root.Id));
        Assert.Empty(_versions.All);
        Assert.Equal((0L, 0L), (SpaceUsed, UserUsed));
        Assert.All(_blobs.Rows.Values, row => Assert.Equal(0, row.RefCount));
    }

    [Fact]
    public async Task Purging_publishes_every_version_with_its_ancestors_and_was_current_and_the_nodes_after_the_work()
    {
        var (fotos, year, a, _) = FotosWithTwoFiles();
        Trash(fotos);

        await Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);

        var purged = _events.Published.OfType<FileVersionPurged>().ToList();
        Assert.Equal(3, purged.Count);
        Assert.All(purged, p => Assert.Equal(FilePurgeReason.Trash, p.Reason));
        Assert.All(purged, p => Assert.Equal([year.Id.Value, fotos.Id.Value, _root.Id.Value], p.AncestorIds));
        var ofA = purged.Where(p => p.NodeId == a.Id.Value).ToList();
        Assert.Equal(("a.jpg", 1, 1), (ofA[0].Name, ofA.Count(p => p.WasCurrent), ofA.Count(p => !p.WasCurrent)));
        Assert.Equal(1, purged.Count(p => p.NodeId != a.Id.Value && p.WasCurrent));
        var nodePurged = Assert.Single(_events.Published.OfType<NodePurged>());
        Assert.Equal((_space.Id.Value, 4), (nodePurged.SpaceId, nodePurged.NodeIds.Count));
    }

    [Fact]
    public async Task Purging_audits_the_node_with_its_counts()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);

        await Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, "10.0.0.1", default);

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.NodePurged, AuditOutcome.Succeeded, fotos.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal(("Fotos", "4", "3", "30"), (record.Details!["name"], record.Details["nodeCount"], record.Details["versionsPurged"], record.Details["bytesFreed"]));
        Assert.Equal([(NodeActions.Delete, fotos.Id.Value)], _authorization.Checked);
    }

    // Escenario: sin confirmación
    [Fact]
    public async Task Purging_without_confirmation_is_rejected_and_changes_nothing()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);

        var error = await Fails(() => Sut().PurgeNodeAsync(_principal, fotos.Id.Value, false, null, default));

        Assert.Equal("confirmation_required", error.Code);
        Assert.Equal(3, _versions.All.Count);
        Assert.Equal(NodeState.Trashed, _nodes.Nodes[fotos.Id].State);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    // Escenario: Nodo que no está en la papelera
    [Fact]
    public async Task Purging_an_active_node_is_not_in_trash()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();

        var error = await Fails(() => Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default));

        Assert.Equal("not_in_trash", error.Code);
        Assert.Equal(3, _versions.All.Count);
    }

    [Fact]
    public async Task Purging_a_node_that_only_went_with_its_ancestor_is_not_a_trash_root()
    {
        var (fotos, year, _, _) = FotosWithTwoFiles();
        Trash(fotos);

        var error = await Fails(() => Sut().PurgeNodeAsync(_principal, year.Id.Value, true, null, default));

        Assert.Equal("not_a_trash_root", error.Code);
        Assert.Equal(3, _versions.All.Count);
    }

    [Fact]
    public async Task Purging_an_unknown_node_is_node_not_found()
    {
        var error = await Fails(() => Sut().PurgeNodeAsync(_principal, Guid.NewGuid(), true, null, default));

        Assert.Equal("node_not_found", error.Code);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Purging_without_delete_is_denied_audited_and_changes_nothing()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);
        _authorization.Denied.Add((NodeActions.Delete, fotos.Id.Value));

        var error = await Fails(() => Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default));

        Assert.Equal("node_action_denied", error.Code);
        Assert.Equal(3, _versions.All.Count);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        Assert.Empty(_events.Published);
    }

    // Escenario: raíces de papelera anidadas
    [Fact]
    public async Task Purging_a_trash_root_also_purges_the_trash_roots_nested_in_it()
    {
        var fotos = Add(_root, "Fotos");
        var year = Add(fotos, "2026");
        AddFile(year, "a.jpg");
        var inner = Add(fotos, "Viejas");
        AddFile(inner, "old.jpg");
        Trash(inner, TimeSpan.FromDays(10));
        Trash(fotos, TimeSpan.FromDays(1));

        await Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);

        Assert.Equal([_root.Id], _nodes.Nodes.Keys);
        Assert.Empty(_versions.All);
        Assert.Equal(0, SpaceUsed);
    }

    // Escenario: vaciar la papelera de un Espacio
    [Fact]
    public async Task Emptying_the_trash_purges_every_root_requires_admin_and_audits_once()
    {
        var folders = new[] { "A", "B", "C" }.Select(n => Add(_root, n)).ToList();
        foreach (var folder in folders)
        {
            AddFile(folder, "f.txt");
            Trash(folder);
        }
        var alive = Add(_root, "Viva");

        var result = await Sut().EmptyAsync(_principal, _space.Id.Value, true, "10.0.0.1", default);

        Assert.Equal(3, result.PurgedRoots);
        Assert.Equal([_root.Id, alive.Id], _nodes.Nodes.Keys.OrderBy(k => k == _root.Id ? 0 : 1));
        Assert.Equal(0, SpaceUsed);
        Assert.Equal([(NodeActions.Admin, _root.Id.Value)], _authorization.Checked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.TrashEmptied, AuditOutcome.Succeeded, _root.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal("3", record.Details!["purgedRoots"]);
    }

    [Fact]
    public async Task Emptying_the_trash_without_confirmation_or_admin_purges_nothing()
    {
        var folder = Add(_root, "A");
        AddFile(folder, "f.txt");
        Trash(folder);

        var error = await Fails(() => Sut().EmptyAsync(_principal, _space.Id.Value, false, null, default));
        Assert.Equal("confirmation_required", error.Code);

        _authorization.Denied.Add((NodeActions.Admin, _root.Id.Value));
        error = await Fails(() => Sut().EmptyAsync(_principal, _space.Id.Value, true, null, default));
        Assert.Equal("node_action_denied", error.Code);

        Assert.Single(_versions.All);
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Emptying_the_trash_of_an_unknown_space_is_space_not_found()
    {
        var error = await Fails(() => Sut().EmptyAsync(_principal, Guid.NewGuid(), true, null, default));

        Assert.Equal("space_not_found", error.Code);
    }

    [Fact]
    public async Task Emptying_counts_a_nested_root_that_went_with_its_parent_only_once()
    {
        var fotos = Add(_root, "Fotos");
        var inner = Add(fotos, "Viejas");
        AddFile(inner, "old.jpg");
        Trash(inner, TimeSpan.FromDays(10));
        Trash(fotos, TimeSpan.FromDays(1));

        var result = await Sut().EmptyAsync(_principal, _space.Id.Value, true, null, default);

        Assert.Equal(1, result.PurgedRoots);
        Assert.Equal([_root.Id], _nodes.Nodes.Keys);
    }

    // Escenario: purga de Nodos caducados
    [Fact]
    public async Task The_expired_pass_purges_only_the_roots_past_their_trash_days_and_audits_one_aggregate()
    {
        var old = Add(_root, "Vieja");
        AddFile(old, "a.txt");
        Trash(old, TimeSpan.FromDays(31));
        var recent = Add(_root, "Reciente");
        AddFile(recent, "b.txt");
        Trash(recent, TimeSpan.FromDays(10));

        var result = await Sut().ExecuteExpiredAsync(default);

        Assert.Equal((1, 2, 1, 10L, 0), (result.RootsPurged, result.NodesPurged, result.VersionsPurged, result.BytesFreed, result.FailedRoots));
        Assert.DoesNotContain(old.Id, _nodes.Nodes.Keys);
        Assert.Contains(recent.Id, _nodes.Nodes.Keys);
        Assert.Single(_versions.All);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.TrashExpired, AuditOutcome.Succeeded), (record.Action, record.Outcome));
        Assert.Null(record.NodeId);
    }

    [Fact]
    public async Task The_expired_pass_with_nothing_expired_writes_no_audit()
    {
        var recent = Add(_root, "Reciente");
        Trash(recent, TimeSpan.FromDays(10));

        var result = await Sut().ExecuteExpiredAsync(default);

        Assert.Equal(0, result.RootsPurged);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    // Escenario: purga interrumpida
    [Fact]
    public async Task The_expired_pass_resumes_a_root_whose_purge_started_even_if_it_has_not_expired()
    {
        var started = Add(_root, "Mitad");
        AddFile(started, "a.txt");
        Trash(started, TimeSpan.FromDays(1), purgeStarted: true);

        var result = await Sut().ExecuteExpiredAsync(default);

        Assert.Equal(1, result.RootsPurged);
        Assert.DoesNotContain(started.Id, _nodes.Nodes.Keys);
    }

    [Fact]
    public async Task A_purge_that_breaks_off_keeps_the_batches_done_and_the_next_call_finishes_it_discounting_each_Version_once()
    {
        var fotos = Add(_root, "Fotos");
        for (var i = 0; i < 5; i++)
            AddFile(fotos, $"{i}.txt");
        Trash(fotos);
        _nodes.OnPurgeBatch = n => { if (n == 2) throw new InvalidOperationException("crash"); };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut(batchSize: 2).PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default));

        Assert.NotNull(_nodes.Nodes[fotos.Id].PurgeStartedAt);
        Assert.Equal(3, _versions.All.Count);
        Assert.Equal(30, SpaceUsed);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.NodePurged && r.Outcome == AuditOutcome.Failed);

        _nodes.OnPurgeBatch = null;
        await Sut(batchSize: 2).PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);

        Assert.Equal([_root.Id], _nodes.Nodes.Keys);
        Assert.Equal((0L, 0L), (SpaceUsed, UserUsed));
        Assert.All(_blobs.Rows.Values, row => Assert.Equal(0, row.RefCount));
    }

    [Fact]
    public async Task The_expired_pass_goes_on_with_the_other_roots_when_one_breaks_off_and_counts_it()
    {
        var first = Add(_root, "Primera");
        AddFile(first, "a.txt");
        Trash(first, TimeSpan.FromDays(40));
        var second = Add(_root, "Segunda");
        AddFile(second, "b.txt");
        Trash(second, TimeSpan.FromDays(35));
        _nodes.OnPurgeBatch = n => { if (n == 1) throw new InvalidOperationException("crash"); };

        var result = await Sut().ExecuteExpiredAsync(default);

        Assert.Equal((1, 1), (result.RootsPurged, result.FailedRoots));
        Assert.Contains(first.Id, _nodes.Nodes.Keys);
        Assert.DoesNotContain(second.Id, _nodes.Nodes.Keys);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.TrashExpired);
    }

    [Fact]
    public async Task The_expired_pass_stops_when_cancelled_between_batches_and_reports_it()
    {
        var fotos = Add(_root, "Fotos");
        for (var i = 0; i < 6; i++)
            AddFile(fotos, $"{i}.txt");
        Trash(fotos, TimeSpan.FromDays(40));
        using var cts = new CancellationTokenSource();
        _nodes.OnPurgeBatch = n => { if (n == 1) cts.Cancel(); };

        var result = await Sut(batchSize: 2).ExecuteExpiredAsync(cts.Token);

        Assert.NotNull(result.Interruption);
        Assert.Equal(0, result.RootsPurged);
        Assert.NotNull(_nodes.Nodes[fotos.Id].PurgeStartedAt);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.TrashExpired && r.Outcome == AuditOutcome.Failed);
    }

    // Una purga que no borro nada y pierde (StorageBusy) no deja una auditoria Failed con interruption
    [Fact]
    public async Task A_purge_that_deleted_nothing_and_ends_busy_is_not_audited_as_an_interruption()
    {
        var fotos = Add(_root, "Fotos");
        AddFile(fotos, "a.txt");
        Trash(fotos, TimeSpan.FromDays(1));
        _nodes.OnPurgeBatch = _ => throw new StorageBusyException("retries exhausted");

        await Assert.ThrowsAsync<StorageBusyException>(() => Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default));

        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.NodePurged);
    }

    // Los errores por raiz del trabajo diario se acumulan para el MaintenanceRun
    [Fact]
    public async Task The_expired_pass_reports_the_error_of_each_failed_root()
    {
        var a = Add(_root, "A");
        var b = Add(_root, "B");
        AddFile(a, "a.txt");
        AddFile(b, "b.txt");
        Trash(a, TimeSpan.FromDays(40));
        Trash(b, TimeSpan.FromDays(40));
        _nodes.OnPurgeBatch = _ => throw new InvalidOperationException("boom");

        var result = await Sut().ExecuteExpiredAsync(default);

        Assert.Equal(2, result.FailedRoots);
        Assert.Equal(2, result.Errors!.Count);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.TrashExpired && r.Outcome == AuditOutcome.Failed);
    }

    // Reglas 6.4 y N5
    [Fact]
    public async Task The_first_batch_takes_the_space_lock_and_the_later_ones_do_not()
    {
        var fotos = Add(_root, "Fotos");
        for (var i = 0; i < 5; i++)
            AddFile(fotos, $"{i}.txt");
        Trash(fotos);

        await Sut(batchSize: 2).PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);

        Assert.Equal(["tree"], _nodes.Locks);
        Assert.Equal(["purge:first", "purge:next", "purge:next"], _log.Where(l => l.StartsWith("purge:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Blobs_are_locked_in_one_ordered_call_after_the_nodes_and_before_the_counters()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);

        await Sut().PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);

        var first = _log.FindIndex(l => l.StartsWith("purge:", StringComparison.Ordinal));
        var lockIndex = _log.FindIndex(l => l.StartsWith("blob:lock:", StringComparison.Ordinal));
        var firstRelease = _log.FindIndex(l => l == "blob:ref-");
        var firstCounter = _log.FindIndex(l => l.StartsWith("counter:", StringComparison.Ordinal));
        Assert.Single(_log, l => l.StartsWith("blob:lock:", StringComparison.Ordinal));
        Assert.True(first < lockIndex && lockIndex < firstRelease && firstRelease < firstCounter, string.Join(" | ", _log));
    }

    [Fact]
    public async Task A_second_purge_of_a_root_that_is_already_gone_discounts_nothing_more_N5()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);
        var sut = Sut();
        await sut.PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default);
        _counters.Used[UsageScope.ForSpace(_space.Id)] = 77; // what another Version added since

        var error = await Fails(() => sut.PurgeNodeAsync(_principal, fotos.Id.Value, true, null, default));

        Assert.Equal("node_not_found", error.Code);
        Assert.Equal(77, SpaceUsed);
    }

    private PurgeTrash SutOn(IStorageUnitOfWork uow, int batchSize = 500) =>
        new(_nodes, _spaces, _versions, _versions, _blobs, _counters, _userQuotas, uow, new FixedStorageSettings(), new NodeAccessGuard(_authorization, _audit, _time), _audit, _events, _time)
        { BatchSize = batchSize };

    [Fact]
    public async Task A_cancellation_after_the_commit_of_the_only_batch_of_a_purge_still_succeeds_audits_and_publishes()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork());

        await SutOn(uow).PurgeNodeAsync(_principal, fotos.Id.Value, true, null, uow.Token);

        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.NodePurged);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Contains(_events.Published, e => e is FileVersionPurged);
    }

    [Fact]
    public async Task A_purge_cut_between_batches_audits_what_was_purged_and_publishes_its_events()
    {
        var (fotos, _, _, _) = FotosWithTwoFiles();
        Trash(fotos);
        var uow = new CancellingUnitOfWork(new FakeUnitOfWork());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SutOn(uow, batchSize: 1).PurgeNodeAsync(_principal, fotos.Id.Value, true, null, uow.Token));

        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.NodePurged);
        Assert.Equal(AuditOutcome.Failed, record.Outcome);
        Assert.Equal("cancelled", record.Details["interruption"]);
        Assert.NotEqual("0", record.Details["versionsPurged"]);
        Assert.Equal(record.Details["versionsPurged"], _events.Published.OfType<FileVersionPurged>().Count().ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
