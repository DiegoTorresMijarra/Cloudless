using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

internal sealed class FakeNodeRepository : INodeRepository
{
    public Dictionary<NodeId, Node> Nodes { get; } = [];
    public int Inserts { get; private set; }
    public ChildrenQuery? LastQuery { get; private set; }

    /// <summary>Runs before every <see cref="GetAsync"/> of a Node, so a test can change the tree between two reads.</summary>
    public Action<NodeId>? OnRead { get; set; }

    public Task<Node?> GetAsync(NodeId id, CancellationToken ct)
    {
        OnRead?.Invoke(id);
        // A copy, like the real repository: a use case that mutates what it read and then fails must not change the stored Node.
        return Task.FromResult(
            Nodes.TryGetValue(id, out var n)
                ? Node.Rehydrate(n.Id, n.SpaceId, n.ParentId, n.Kind, n.Name, n.DeviceId, n.State, n.TrashedAt, n.TrashedBy, n.TrashRootId, n.PurgeStartedAt, n.CreatedAt, n.UpdatedAt)
                : null);
    }

    /// <summary>How many times the active child was looked up.</summary>
    public int Lookups { get; private set; }

    /// <summary>Changes what the ordered lock returns (a Node that changed between the lookup and the lock).</summary>
    public Func<IReadOnlyList<Node>, IReadOnlyList<Node>>? AfterLock { get; set; }

    public Task<IReadOnlySet<string>> FindActiveChildNamesAsync(NodeId parentId, IReadOnlyCollection<string> normalizedNames, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<string>>(Nodes.Values.Where(n => n.ParentId == parentId && n.State == NodeState.Active && normalizedNames.Contains(n.Name.NormalizedName))
            .Select(n => n.Name.NormalizedName).ToHashSet(StringComparer.Ordinal));

    public Task<Node?> FindActiveChildAsync(NodeId parentId, string normalizedName, CancellationToken ct) =>
        Task.FromResult(CountLookup() ? Nodes.Values.FirstOrDefault(n => n.ParentId == parentId && n.State == NodeState.Active && n.Name.NormalizedName == normalizedName) : null);

    private bool CountLookup()
    {
        Lookups++;
        return true;
    }

    public Task<Page<NodeListItem>> ListChildrenAsync(NodeId parentId, ChildrenQuery query, CancellationToken ct)
    {
        LastQuery = query;
        var all = Nodes.Values.Where(n => n.ParentId == parentId && n.State == NodeState.Active)
            .Where(n => query.Cursor is null || string.CompareOrdinal(n.Name.NormalizedName, query.Cursor) > 0)
            .OrderBy(n => n.Name.NormalizedName, StringComparer.Ordinal).Take(query.PageSize + 1).ToList();
        var items = all.Take(query.PageSize).Select(n => new NodeListItem(n.Id, n.Kind, n.Name, n.DeviceId, n.UpdatedAt)).ToList();
        return Task.FromResult(new Page<NodeListItem>(items, all.Count > query.PageSize ? all[query.PageSize - 1].Name.NormalizedName : null));
    }

    public Task<IReadOnlyList<NodeAncestor>> GetAncestorsAsync(NodeId id, CancellationToken ct)
    {
        var list = new List<NodeAncestor>();
        for (var current = Nodes.GetValueOrDefault(id); current is not null; current = current.ParentId is { } p ? Nodes.GetValueOrDefault(p) : null)
            list.Add(new NodeAncestor(current, list.Count));
        return Task.FromResult<IReadOnlyList<NodeAncestor>>(list);
    }

    public Task AddAsync(Node node, CancellationToken ct)
    {
        BeforeAdd?.Invoke(node);
        if (Nodes.Values.Any(n => n.ParentId == node.ParentId && n.State == NodeState.Active && n.Name.NormalizedName == node.Name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.NameConflict);
        Nodes[node.Id] = node;
        Inserts++;
        return Task.CompletedTask;
    }

    public async Task<Node?> LockParentForInsertAsync(NodeId parentId, CancellationToken ct)
    {
        var parent = await GetAsync(parentId, ct);
        // Like the real repository: the state is checked under the lock.
        return parent is { State: NodeState.Trashed } ? throw new StorageDomainException(StorageErrorCodes.NodeInTrash) : parent;
    }

    /// <summary>Like the closure: the Node counts as being in its own subtree.</summary>
    public Task<bool> IsInSubtreeAsync(NodeId node, IReadOnlyCollection<NodeId> roots, CancellationToken ct) =>
        Task.FromResult(GetAncestorsAsync(node, ct).Result.Any(a => roots.Contains(a.Node.Id)));

    public Task<SubtreeStats> GetSubtreeStatsAsync(NodeId root, CancellationToken ct)
    {
        var below = Nodes.Values.Where(n => n.Id != root && GetAncestorsAsync(n.Id, ct).Result.Any(a => a.Node.Id == root)).ToList();
        var height = below.Count == 0 ? 0 : below.Max(n => GetAncestorsAsync(n.Id, ct).Result.First(a => a.Node.Id == root).Depth);
        return Task.FromResult(new SubtreeStats(height, below.Any(n => n.Kind == NodeKind.DeviceRoot)));
    }

    /// <summary>Applied moves and renames, in order, and the locks taken (to assert the protocol).</summary>
    public List<string> Writes { get; } = [];

    /// <summary>Bytes of all the Versions of a Node, for a move between Spaces.</summary>
    public Dictionary<NodeId, long> Sizes { get; } = [];

    public async Task<int> CountSubtreeAsync(NodeId root, int limit, CancellationToken ct) =>
        Math.Min(limit, (await GetSubtreeTransferAsync(root, ct)).Nodes);

    public Task<IReadOnlyList<NodeId>> ListSubtreeIdsAsync(NodeId root, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NodeId>>(Nodes.Values.Where(n => GetAncestorsAsync(n.Id, ct).Result.Any(a => a.Node.Id == root)).Select(n => n.Id).Take(limit).ToList());

    public Task<SubtreeTransfer> GetSubtreeTransferAsync(NodeId root, CancellationToken ct)
    {
        var all = Nodes.Values.Where(n => GetAncestorsAsync(n.Id, ct).Result.Any(a => a.Node.Id == root)).ToList();
        return Task.FromResult(new SubtreeTransfer(all.Count, all.Sum(n => Sizes.GetValueOrDefault(n.Id)), all.Count(n => n.IsTrashed), all.Any(n => n.PurgeStartedAt is not null)));
    }

    public Task MoveAsync(NodeId id, NodeId newParentId, NodeName name, CancellationToken ct)
    {
        var node = Nodes[id];
        if (Nodes.Values.Any(n => n.Id != id && n.ParentId == newParentId && n.State == NodeState.Active && n.Name.NormalizedName == name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.NameConflict);
        var target = Nodes[newParentId];
        Nodes[id] = Node.Rehydrate(node.Id, node.SpaceId, target.Id, node.Kind, name, node.DeviceId, node.State, node.TrashedAt, node.TrashedBy, node.TrashRootId,
            node.PurgeStartedAt, node.CreatedAt, node.UpdatedAt);
        Writes.Add($"move {node.Name.Value}->{target.Name.Value}/{name.Value}");
        // Like the real repository: the subtree takes the Space of its new parent.
        foreach (var n in Nodes.Values.Where(n => n.SpaceId != target.SpaceId && GetAncestorsAsync(n.Id, ct).Result.Any(a => a.Node.Id == id)).ToList())
            Nodes[n.Id] = Node.Rehydrate(n.Id, target.SpaceId, n.ParentId, n.Kind, n.Name, n.DeviceId, n.State, n.TrashedAt, n.TrashedBy, n.TrashRootId,
                n.PurgeStartedAt, n.CreatedAt, n.UpdatedAt);
        return Task.CompletedTask;
    }

    public Task RenameAsync(NodeId id, NodeName name, CancellationToken ct)
    {
        var node = Nodes[id];
        if (Nodes.Values.Any(n => n.Id != id && n.ParentId == node.ParentId && n.State == NodeState.Active && n.Name.NormalizedName == name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.NameConflict);
        Nodes[id] = Node.Rehydrate(node.Id, node.SpaceId, node.ParentId, node.Kind, name, node.DeviceId, node.State, node.TrashedAt, node.TrashedBy, node.TrashRootId,
            node.PurgeStartedAt, node.CreatedAt, node.UpdatedAt);
        Writes.Add($"rename {node.Name.Value}->{name.Value}");
        return Task.CompletedTask;
    }

    /// <summary>Locks taken by the use cases, in order (<c>tree</c>, <c>subtree:id</c>).</summary>
    public List<string> Locks { get; } = [];

    public Task LockTreeAsync(SpaceId space, CancellationToken ct)
    {
        Locks.Add("tree");
        return Task.CompletedTask;
    }
    /// <summary>Runs when a lock on a Node is taken: a test uses it to change the tree the way a concurrent request would between the read and the lock.</summary>
    public Action<NodeId>? OnLock { get; set; }

    public Task<Node?> LockForUpdateAsync(NodeId id, CancellationToken ct)
    {
        OnLock?.Invoke(id);
        return GetAsync(id, ct);
    }

    public Task LockSubtreeForUpdateAsync(NodeId root, CancellationToken ct)
    {
        Locks.Add($"subtree:{root.Value:D}");
        OnLock?.Invoke(root);
        return Task.CompletedTask;
    }

    /// <summary>What a test wants to see in order (lock requests, inserts); shared with the other fakes of the same test.</summary>
    public List<string> Log { get; set; } = [];

    /// <summary>Runs just before an insert: a test uses it to make another writer win the race.</summary>
    public Action<Node>? BeforeAdd { get; set; }

    public Task<IReadOnlyList<Node>> LockNodesInOrderAsync(IReadOnlyList<NodeLockRequest> requests, CancellationToken ct)
    {
        var ordered = requests.OrderBy(r => r.Id.Value.ToString("D"), StringComparer.Ordinal).ToList();
        foreach (var r in ordered)
            Log.Add($"node:{r.Mode}:{r.Id.Value:D}");
        IReadOnlyList<Node> locked = ordered.Select(r => Nodes.GetValueOrDefault(r.Id)).OfType<Node>().ToList();
        return Task.FromResult(AfterLock?.Invoke(locked) ?? locked);
    }

    /// <summary>Marks the subtree as <c>NodeTrash</c> would after its locks: every active descendant, with the trash root of the request.</summary>
    public Task<int> TrashSubtreeAsync(NodeId root, PrincipalRef by, DateTimeOffset at, CancellationToken ct)
    {
        Writes.Add($"trash {Nodes[root].Name.Value}");
        var changed = 0;
        foreach (var node in Nodes.Values.ToList())
        {
            if (node.State != NodeState.Active || !GetAncestorsAsync(node.Id, ct).Result.Any(a => a.Node.Id == root)) continue;
            Nodes[node.Id].Trash(by, root, at);
            changed++;
        }
        return Task.FromResult(changed);
    }

    public Task<int> RestoreSubtreeAsync(NodeId trashRoot, NodeId parentId, NodeName name, CancellationToken ct)
    {
        Writes.Add($"restore {Nodes[trashRoot].Name.Value} as {name.Value}");
        var changed = 0;
        foreach (var node in Nodes.Values.ToList())
        {
            if (node.State != NodeState.Trashed || (node.Id != trashRoot && node.TrashRootId != trashRoot)) continue;
            var isRoot = node.Id == trashRoot;
            node.Restore(Now);
            if (isRoot)
                Nodes[node.Id] = Node.Rehydrate(node.Id, node.SpaceId, parentId, node.Kind, name, node.DeviceId, node.State, null, null, null, null, node.CreatedAt, node.UpdatedAt);
            changed++;
        }
        return Task.FromResult(changed);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>How many times the trash was read, and with how many roots the details were asked (to prove there is no N+1).</summary>
    public int TrashPages { get; private set; }
    public List<int> DescribeCalls { get; } = [];

    public Task<Page<TrashEntry>> ListTrashAsync(SpaceId space, TrashQuery query, CancellationToken ct)
    {
        TrashPages++;
        var all = Nodes.Values.Where(n => n.SpaceId == space && n.State == NodeState.Trashed && n.TrashRootId == n.Id)
            .OrderByDescending(n => n.TrashedAt).ThenByDescending(n => n.Id.Value.ToString("D"), StringComparer.Ordinal).ToList();
        // The cursor has the shape of the real repository: ticks|id of the last entry of the previous page.
        var skip = query.Cursor is null ? 0 : all.FindIndex(n => n.Id.Value == Guid.Parse(query.Cursor.Split('|')[1])) + 1;
        var page = all.Skip(skip).Take(query.PageSize).ToList();
        var next = skip + page.Count < all.Count
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{page[^1].TrashedAt!.Value.UtcTicks}|{page[^1].Id.Value:D}") : null;
        return Task.FromResult(new Page<TrashEntry>(page.Select(n => new TrashEntry(n.Id, n.Kind, n.Name, n.ParentId, n.TrashedAt!.Value, n.TrashedBy)).ToList(), next));
    }

    public Task<IReadOnlyDictionary<NodeId, TrashEntryDetails>> DescribeTrashRootsAsync(IReadOnlyCollection<NodeId> roots, CancellationToken ct)
    {
        DescribeCalls.Add(roots.Count);
        IReadOnlyDictionary<NodeId, TrashEntryDetails> result = roots.ToDictionary(r => r, r => new TrashEntryDetails(
            GetAncestorsAsync(r, ct).Result.Where(a => a.Depth > 0 && !a.Node.IsRoot).OrderByDescending(a => a.Depth).Select(a => new TrashParent(a.Node.Id, a.Node.Name.Value)).ToList(), 0));
        return Task.FromResult(result);
    }

    /// <summary><c>TrashDays</c> of every Space (30 unless a test says otherwise).</summary>
    public int TrashDays { get; set; } = 30;

    public Task<IReadOnlyList<NodeId>> ListExpiredTrashRootsAsync(DateTimeOffset now, int batch, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NodeId>>(Nodes.Values
            .Where(n => n.State == NodeState.Trashed && n.TrashRootId == n.Id && (n.PurgeStartedAt is not null || n.TrashedAt!.Value.AddDays(TrashDays) < now))
            .OrderBy(n => n.TrashedAt).ThenBy(n => n.Id.Value).Take(batch).Select(n => n.Id).ToList());

    /// <summary>Deletes the Versions of the Nodes of a purge batch and reports them (the fake of the Versions is another object).</summary>
    public Func<IReadOnlyCollection<NodeId>, IReadOnlyList<PurgedVersion>>? PurgeVersionsOf { get; set; }

    /// <summary>Runs inside <see cref="PurgeTrashedSubtreeAsync"/> after the batch was chosen (1-based batch number) and before it is applied; a test makes it fail or interleave there.</summary>
    public Action<int>? OnPurgeBatch { get; set; }

    private int _purgeBatches;

    /// <summary>Like the real one: the first batch sets <c>PurgeStartedAt</c>; leaves first; the root goes in the last batch.</summary>
    public Task<PurgeResult> PurgeTrashedSubtreeAsync(NodeId trashRoot, int batch, CancellationToken ct)
    {
        var root = Nodes.GetValueOrDefault(trashRoot) ?? throw new InvalidOperationException("no root");
        if (root.State != NodeState.Trashed || root.TrashRootId != root.Id)
            throw new StorageDomainException(StorageErrorCodes.NotInTrash);
        Log.Add(root.PurgeStartedAt is null ? "purge:first" : "purge:next");
        if (root.PurgeStartedAt is null)
            Nodes[root.Id] = Node.Rehydrate(root.Id, root.SpaceId, root.ParentId, root.Kind, root.Name, root.DeviceId, root.State, root.TrashedAt, root.TrashedBy,
                root.TrashRootId, Now, root.CreatedAt, root.UpdatedAt);
        var below = Nodes.Values.Select(n => (Node: n, Depth: GetAncestorsAsync(n.Id, ct).Result.FirstOrDefault(a => a.Node.Id == trashRoot)?.Depth))
            .Where(x => x.Depth is not null).OrderByDescending(x => x.Depth).ThenBy(x => x.Node.Id.Value).Take(batch).Select(x => x.Node).ToList();
        var number = ++_purgeBatches;
        OnPurgeBatch?.Invoke(number);
        var ids = below.Select(n => n.Id).ToList();
        var purged = PurgeVersionsOf?.Invoke(ids) ?? [];
        foreach (var id in ids)
            Nodes.Remove(id);
        return Task.FromResult(new PurgeResult(root.SpaceId, ids.Count, ids.Contains(trashRoot), purged, ids, ids.Contains(trashRoot)));
    }

    /// <summary>Active <c>DeviceRoot</c> of a Device in a Space, set by the tests that need one.</summary>
    public Dictionary<(SpaceId Space, DeviceId Device), Node> ActiveDeviceRoots { get; } = [];

    public Task<Node?> FindDeviceRootAsync(SpaceId space, DeviceId device, CancellationToken ct) =>
        Task.FromResult(ActiveDeviceRoots.TryGetValue((space, device), out var node) ? node : null);
    public Task<IReadOnlyList<NodeId>> ListDeviceRootIdsAsync(DeviceId device, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class NoVersions : IFileVersionRepository, INodeVersioningOverrideRepository
{
    public Task LockIdempotencyKeyAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public Task<IdempotentVersion?> FindByIdempotencyKeyAsync(string key, CancellationToken ct) => Task.FromResult<IdempotentVersion?>(null);
    public Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct) => Task.FromResult<FileVersion?>(null);
    public Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<NodeId, FileVersion>>(new Dictionary<NodeId, FileVersion>());

    /// <summary>What <see cref="CountRetentionCandidatesAsync"/> answers, and the policy it was asked about.</summary>
    public int Candidates { get; set; }
    public VersioningPolicy? CountedWith { get; private set; }

    public Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct)
    {
        CountedWith = policy;
        return Task.FromResult(Candidates);
    }
    public Func<NodeId, VersioningPolicy?>? Nearest { get; set; }
    public Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct) => Task.FromResult(Nearest?.Invoke(node));
    public Func<NodeId, NodeVersioningOverride?>? NearestOverride { get; set; }
    public Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct) => Task.FromResult(NearestOverride?.Invoke(node));
    Task<FileVersion?> IFileVersionRepository.GetAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct) => throw new NotSupportedException();
    public Task AddAsync(FileVersion version, CancellationToken ct) => throw new NotSupportedException();
    public Task UpdateAsync(FileVersion version, CancellationToken ct) => throw new NotSupportedException();
    public Task DeleteAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>The override of the Node itself, if the test gives it one.</summary>
    public Func<NodeId, NodeVersioningOverride?>? Own { get; set; }
    Task<NodeVersioningOverride?> INodeVersioningOverrideRepository.GetAsync(NodeId node, CancellationToken ct) => Task.FromResult(Own?.Invoke(node));
    public Task SetAsync(NodeVersioningOverride value, CancellationToken ct) => throw new NotSupportedException();
    public Task RemoveAsync(NodeId node, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>Issue 0052 (storage.md 5.2, 6.4, 7.2): folders, children and Node queries, with fakes of every port.</summary>
public class NodeUseCasesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly NodeUseCases _sut;
    private readonly IdentityUserSummary _lucia;
    private readonly Node _root;
    private readonly NoVersions _none;

    public NodeUseCasesTests()
    {
        var authorization = new FakeAuthorization(_spaces);
        var time = new FakeTimeProvider(Now);
        _none = new NoVersions();
        var none = _none;
        _sut = new NodeUseCases(_nodes, _spaces, none, none, new FakeUnitOfWork(), new FixedStorageSettings(), new NodeAccessGuard(authorization, _audit, time), FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, time);
        _lucia = _identity.Add("lucia");
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia.Id), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _root = root;
    }

    private static CurrentPrincipal Principal(IdentityUserSummary user) => new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), SessionKind.Pwa);

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAsync<NodeException>(action);

    // Issue 0059: the Node a policy comes from
    [Fact]
    public async Task The_view_names_the_Node_the_effective_policy_comes_from_and_is_null_for_the_Space()
    {
        var plain = await _sut.GetAsync(Principal(_lucia), _root.Id.Value, null, default); // the fake authorizes root Nodes only
        Assert.Null(plain.InheritedFromNodeId);

        var fotos = plain;
        _none.NearestOverride = _ => new NodeVersioningOverride(_root.Id, VersioningPolicy.Create(true, 3, 30), Now, new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, _lucia.Id, new UserId(_lucia.Id)));
        var view = await _sut.GetAsync(Principal(_lucia), fotos.Id, null, default);

        Assert.Equal(_root.Id.Value, view.InheritedFromNodeId);
        Assert.Equal(3, view.EffectiveVersioning.MaxVersions);
    }

    // Escenario: crear una carpeta
    [Fact]
    public async Task The_owner_creates_a_folder_with_its_path_an_audit_entry_and_an_event()
    {
        var view = await _sut.CreateFolderAsync(Principal(_lucia), _root.Id.Value, "Fotos", "10.0.0.1", default);

        Assert.Equal(["Lucía", "Fotos"], view.Path.Select(p => p.Name));
        Assert.Equal("folder", view.Kind);
        Assert.Equal(_root.Id.Value, view.ParentId);
        Assert.Equal(10, view.EffectiveVersioning.MaxVersions);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.NodeCreated, record.Action);
        Assert.Equal(view.Id, record.NodeId);
        Assert.Equal(view.SpaceId.ToString(), record.Details["spaceId"]);
        Assert.Equal("Fotos", record.Details["name"]);
        var created = Assert.IsType<NodeCreated>(Assert.Single(_events.Published));
        Assert.Equal((view.Id, view.SpaceId, _root.Id.Value, "folder"), (created.NodeId, created.SpaceId, created.ParentId, created.Kind));
    }

    // Escenario: nombre repetido con otras mayúsculas
    [Fact]
    public async Task A_name_with_other_case_is_a_name_conflict_and_leaves_no_audit_or_event()
    {
        await _sut.CreateFolderAsync(Principal(_lucia), _root.Id.Value, "Fotos", null, default);
        _audit.Records.Clear();
        _events.Published.Clear();

        var failure = await Fails(() => _sut.CreateFolderAsync(Principal(_lucia), _root.Id.Value, "FOTOS", null, default));

        Assert.Equal("name_conflict", failure.Code);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_user_without_relation_is_denied_on_create_and_list_and_both_are_audited()
    {
        var pablo = Principal(_identity.Add("pablo"));

        var create = await Fails(() => _sut.CreateFolderAsync(pablo, _root.Id.Value, "Intruso", null, default));
        var list = await Fails(() => _sut.ListChildrenAsync(pablo, _root.Id.Value, null, null, null, default));

        Assert.Equal(["node_action_denied", "node_action_denied"], [create.Code, list.Code]);
        Assert.All(_audit.Records, r => Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied), (r.Action, r.Outcome)));
        Assert.Equal(2, _audit.Records.Count);
        Assert.Equal(0, _nodes.Inserts);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task An_unknown_Node_is_node_not_found_before_any_authorization_or_audit()
    {
        var principal = Principal(_lucia);

        Assert.Equal("node_not_found", (await Fails(() => _sut.GetAsync(principal, Guid.NewGuid(), null, default))).Code);
        Assert.Equal("node_not_found", (await Fails(() => _sut.CreateFolderAsync(principal, Guid.NewGuid(), "x", null, default))).Code);
        Assert.Equal("node_not_found", (await Fails(() => _sut.ListChildrenAsync(principal, Guid.NewGuid(), null, null, null, default))).Code);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task An_invalid_name_is_invalid_name()
    {
        var principal = Principal(_lucia);
        Assert.Equal("invalid_name", (await Fails(() => _sut.CreateFolderAsync(principal, _root.Id.Value, "a/b", null, default))).Code);
        Assert.Equal("invalid_name", (await Fails(() => _sut.CreateFolderAsync(principal, _root.Id.Value, null, null, default))).Code);
    }

    // Escenario: listado paginado
    [Fact]
    public async Task Children_are_listed_by_normalized_name_in_pages_with_an_opaque_cursor_and_the_limit_is_capped()
    {
        var principal = Principal(_lucia);
        foreach (var name in new[] { "b", "A", "c", "D", "e" })
            await _sut.CreateFolderAsync(principal, _root.Id.Value, name, null, default);

        var names = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await _sut.ListChildrenAsync(principal, _root.Id.Value, 2, cursor, null, default);
            names.AddRange(page.Items.Select(i => i.Name));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(["A", "b", "c", "D", "e"], names);
        Assert.Equal(3, pages);
        Assert.Equal(5, (await _sut.ListChildrenAsync(principal, _root.Id.Value, 100000, null, null, default)).Items.Count);
        Assert.Equal("invalid_limit", (await Fails(() => _sut.ListChildrenAsync(principal, _root.Id.Value, 0, null, null, default))).Code);
        Assert.Equal("invalid_cursor", (await Fails(() => _sut.ListChildrenAsync(principal, _root.Id.Value, null, "%%", null, default))).Code);
    }

    [Fact]
    public async Task A_limit_above_ListPageMaxSize_is_capped_to_it_and_no_limit_means_the_maximum()
    {
        var principal = Principal(_lucia);
        var max = new FixedStorageSettings().Current.ListPageMaxSize;

        await _sut.ListChildrenAsync(principal, _root.Id.Value, 100000, null, null, default);
        Assert.Equal(max, _nodes.LastQuery!.PageSize);
        await _sut.ListChildrenAsync(principal, _root.Id.Value, null, null, null, default);
        Assert.Equal(max, _nodes.LastQuery!.PageSize);
        await _sut.ListChildrenAsync(principal, _root.Id.Value, 7, null, null, default);
        Assert.Equal(7, _nodes.LastQuery!.PageSize);
    }

    [Theory]
    [InlineData("AA")] // decodes to U+0000
    [InlineData("Cg")] // U+000A
    [InlineData("fw")] // U+007F
    [InlineData("YWJj")] // "abc": lower case is not the normalized form
    [InlineData("w6k")] // lower case "é"
    public async Task A_cursor_that_is_not_a_normalized_name_is_invalid_cursor(string cursor)
    {
        var failure = await Fails(() => _sut.ListChildrenAsync(Principal(_lucia), _root.Id.Value, null, cursor, null, default));

        Assert.Equal("invalid_cursor", failure.Code);
    }

    [Fact]
    public async Task A_cursor_longer_than_255_characters_is_invalid_cursor()
    {
        var cursor = Convert.ToBase64String(new string('A', 256).Select(c => (byte)c).ToArray()).TrimEnd('=');

        var failure = await Fails(() => _sut.ListChildrenAsync(Principal(_lucia), _root.Id.Value, null, cursor, null, default));

        Assert.Equal("invalid_cursor", failure.Code);
    }
}
