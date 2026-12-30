using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Fakes shared by the cleanup tests of issue 0091 (handlers and <c>ReconcileAcl</c>), Application layer.</summary>
internal sealed class CleanupAcls : INodeAclRepository
{
    /// <summary>NodeId to SpaceId of every stored NodeAcl.</summary>
    public SortedDictionary<Guid, Guid> Rows { get; } = [];

    public Task<int> DeleteByNodesAsync(IReadOnlyCollection<Guid> nodes, CancellationToken ct) => Task.FromResult(nodes.Count(Rows.Remove));

    public Task<IReadOnlyList<Guid>> ListNodeIdsBySpacePageAsync(Guid space, Guid? after, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(Rows.Where(r => r.Value == space && (after is null || r.Key.CompareTo(after.Value) > 0)).Select(r => r.Key).Take(take).ToList());

    public Task<int> SetSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct)
    {
        var changed = nodes.Where(n => Rows.TryGetValue(n, out var current) && current != space).ToList();
        changed.ForEach(n => Rows[n] = space);
        return Task.FromResult(changed.Count);
    }

    public Task<int> DeleteByNodesInSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct) =>
        Task.FromResult(nodes.Count(n => Rows.TryGetValue(n, out var current) && current == space && Rows.Remove(n)));

    public Task<IReadOnlyList<Guid>> ListNodeIdsPageAsync(Guid? after, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(Rows.Keys.Where(k => after is null || k.CompareTo(after.Value) > 0).Take(take).ToList());

    public Task<NodeAcl?> GetAsync(Guid node, CancellationToken ct) => throw new NotSupportedException();
    public Task<AclSlice> GetPathAcesAsync(IReadOnlyList<Guid> path, CancellationToken ct) => throw new NotSupportedException();
    public Task<AclSlice> GetSliceAsync(IReadOnlyList<Guid> path, Guid user, IReadOnlyCollection<Guid> groups, CancellationToken ct) => throw new NotSupportedException();
    public Task<NodeAcl> LockForUpdateAsync(Guid node, Guid space, CancellationToken ct) => throw new NotSupportedException();
    public Task SaveAsync(NodeAcl acl, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<Guid> ListNodeIdsAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<SharedEntry>> ListSharedWithAsync(Guid user, IReadOnlyCollection<Guid> groups, PageRequest page, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class CleanupAssignments : IAdminAssignmentRepository
{
    public List<AssignmentRow> Rows { get; } = [];

    public void Add(Guid admin, AdminTargetType type, Guid target) => Rows.Add(new AssignmentRow(admin, type, target));

    /// <summary>Runs after each page is read: lets a test change the table between two pages, as a concurrent request would.</summary>
    public Action? AfterListPage { get; set; }

    public Task<IReadOnlyList<AssignmentRow>> ListPageAsync(AssignmentRow? after, int take, CancellationToken ct)
    {
        IReadOnlyList<AssignmentRow> page = Rows.OrderBy(Key, StringComparer.Ordinal)
            .Where(r => after is null || StringComparer.Ordinal.Compare(Key(r), Key(after)) > 0).Take(take).ToList();
        AfterListPage?.Invoke();
        return Task.FromResult(page);
    }

    private static string Key(AssignmentRow r) => $"{r.AdminUserId:N}|{r.TargetType}|{r.TargetId:N}";

    public Task<IReadOnlyList<StoredAssignment>> ListAsync(Guid admin, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StoredAssignment>>(Rows.Where(r => r.AdminUserId == admin)
            .Select(r => new StoredAssignment(r.TargetType, r.TargetId, DateTimeOffset.UnixEpoch, AdminAssignmentOrigin.Manual)).ToList());

    public Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TargetAdminRow>>(Rows.Where(r => r.TargetType == target.Type && r.TargetId == target.Id)
            .Select(r => new TargetAdminRow(r.AdminUserId, AdminAssignmentOrigin.Manual)).ToList());

    public Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult(Rows.RemoveAll(r => r.AdminUserId == admin && r.TargetType == target.Type && r.TargetId == target.Id) > 0);

    public Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct) => Task.FromResult(Rows.RemoveAll(r => r.AdminUserId == admin));

    public Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult(Rows.RemoveAll(r => r.TargetType == target.Type && r.TargetId == target.Id));

    public Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
    public Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class CleanupIdentity(params IdentityUserSummary[] users) : IIdentityQueries
{
    public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Answers queued for a user, consumed one per read before falling back to the fixed users: simulates a role that changes between reads.</summary>
    public Dictionary<Guid, Queue<IdentityUserSummary?>> Script { get; } = [];

    public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(Script.TryGetValue(userId, out var queue) && queue.Count > 0 ? queue.Dequeue() : users.FirstOrDefault(u => u.Id == userId));
    public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class CleanupStorage : IStorageQueries
{
    public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => throw new NotSupportedException();
    public HashSet<Guid> ExistingNodes { get; } = [];

    /// <summary>Space of each Node that is not in <see cref="DefaultSpace"/>; a Node listed here exists.</summary>
    public Dictionary<Guid, Guid> NodeSpaces { get; } = [];
    public Guid DefaultSpace { get; set; }

    /// <summary>When set, every location read fails with it: a read failure is not the same as a missing Node.</summary>
    public Exception? LocationFailure { get; set; }

    /// <summary>Subtree of each moved Node, itself included.</summary>
    public Dictionary<Guid, List<Guid>> Subtrees { get; } = [];

    /// <summary>Size of every subtree page served.</summary>
    public List<int> SubtreePages { get; } = [];

    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct)
    {
        IReadOnlyList<Guid> page = Subtrees.GetValueOrDefault(rootId, []).Order().Where(id => cursor is null || id.CompareTo(cursor.Value) > 0).Take(limit).ToList();
        SubtreePages.Add(page.Count);
        return Task.FromResult(page);
    }
    public Dictionary<Guid, StorageSpaceState> Spaces { get; } = [];

    public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(nodeIds.Where(ExistingNodes.Contains).ToDictionary(id => id, id => "node"));

    public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Spaces.TryGetValue(spaceId, out var state) ? new StorageSpaceSummary(spaceId, Guid.NewGuid(), "space", Guid.NewGuid(), state) : null);

    public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) =>
        LocationFailure is not null
            ? Task.FromException<IReadOnlyDictionary<Guid, NodeLocation>>(LocationFailure)
            : Task.FromResult<IReadOnlyDictionary<Guid, NodeLocation>>(nodeIds.Distinct().Where(id => ExistingNodes.Contains(id) || NodeSpaces.ContainsKey(id))
                .ToDictionary(id => id, id => new NodeLocation(NodeSpaces.GetValueOrDefault(id, DefaultSpace), Guid.NewGuid(), StorageNodeKind.Folder, null, StorageNodeState.Active)));

    public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class CleanupUnitOfWork : IAuthorizationUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    public Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct) => read(ct);
}

internal sealed class CleanupCache : IAuthorizationRequestCache
{
    public int Clears { get; private set; }
    public Task<T> GetOrAddAsync<T>(string kind, object key, Func<Task<T>> factory) => factory();
    public void Clear() => Clears++;
}

internal sealed class CleanupAudit : IAuditLog
{
    public List<AuditRecord> Records { get; } = [];
    public Task RecordAsync(AuditRecord record, CancellationToken ct) { Records.Add(record); return Task.CompletedTask; }
}

internal sealed class CleanupEvents : IAuthorizationEventPublisher
{
    public List<IAuthorizationEvent> Published { get; } = [];
    public Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
}
