using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>The real policy of E3 (issue 0077) over in-memory ports built from the <see cref="AuthorizationWorld"/>.</summary>
public sealed class AuthorizationServiceContractTestsOverMemory : AuthorizationServiceContractTests
{
    protected override Task<IAuthorizationService> CreateAsync(AuthorizationWorld world) =>
        Task.FromResult<IAuthorizationService>(new MemoryRig(world).Service);
}

/// <summary>The service under test with its fakes, counters and the audit capture.</summary>
internal sealed class MemoryRig
{
    public MemoryRig(AuthorizationWorld world, AuthorizationSettingsSnapshot? settings = null, params IDeviceReachContributor[] contributors)
    {
        Storage = new InMemoryStorageQueries(world);
        Acls = new InMemoryAclRepository(world);
        Groups = new InMemoryGroupRepository(world);
        Assignments = new InMemoryAssignmentRepository(world);
        Cache = new AuthorizationRequestCache();
        Service = new AuthorizationService(
            Storage, new InMemoryIdentityQueries(world), Acls, Groups, Assignments,
            new InMemoryUnitOfWork(), new FixedSettings(settings ?? new AuthorizationSettingsSnapshot()), Cache, Audit, TimeProvider.System, contributors);
        var identity = new InMemoryIdentityQueries(world);
        Scope = new AdministrationScope(Storage, identity, Assignments, new InMemoryUnitOfWork(), Cache);
        AssignmentUseCases = new AdminAssignmentService(identity, Storage, Assignments, new InMemoryUnitOfWork(), Cache, Audit, Events, TimeProvider.System);
        AclUseCases = new DeviceCloud.Authorization.Application.Acl.AclService(
            Storage, identity, Acls, Groups, Assignments, new InMemoryUnitOfWork(), new FixedSettings(settings ?? new AuthorizationSettingsSnapshot()), Cache, Audit, Events, TimeProvider.System, Service);
        Directory = new DeviceCloud.Authorization.Application.Directory.DirectoryService(
            Storage, identity, Acls, Groups, Assignments, new InMemoryUnitOfWork(), new FixedSettings(settings ?? new AuthorizationSettingsSnapshot()), Cache, Audit, TimeProvider.System);
    }

    public DeviceCloud.Authorization.Application.Acl.AclService AclUseCases { get; }
    public DeviceCloud.Authorization.Application.Directory.DirectoryService Directory { get; }

    public AdministrationScope Scope { get; }
    public AdminAssignmentService AssignmentUseCases { get; }
    public CapturingEventPublisher Events { get; } = new();

    public InMemoryStorageQueries Storage { get; }
    public InMemoryAclRepository Acls { get; }
    public InMemoryGroupRepository Groups { get; }
    public InMemoryAssignmentRepository Assignments { get; }
    public AuthorizationRequestCache Cache { get; }
    public CapturingAuditLog Audit { get; } = new();
    public AuthorizationService Service { get; }
}

internal sealed class CapturingEventPublisher : IAuthorizationEventPublisher
{
    public List<IAuthorizationEvent> Published { get; } = [];

    public Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct)
    {
        Published.Add(@event);
        return Task.CompletedTask;
    }
}

internal sealed class FixedSettings(AuthorizationSettingsSnapshot snapshot) : IAuthorizationSettings
{
    public AuthorizationSettingsSnapshot Current => snapshot;
}

internal sealed class CapturingAuditLog : IAuditLog
{
    public List<AuditRecord> Records { get; } = [];

    public Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        Records.Add(record);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryUnitOfWork : IAuthorizationUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);

    public Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct) => read(ct);
}

internal sealed class InMemoryAclRepository(AuthorizationWorld world) : INodeAclRepository
{
    public int SliceCalls { get; private set; }

    public Task<AclSlice> GetSliceAsync(IReadOnlyList<Guid> path, Guid user, IReadOnlyCollection<Guid> groups, CancellationToken ct)
    {
        SliceCalls++;
        var nodes = new List<PathNode>();
        foreach (var id in path)
        {
            if (!world.Acls.TryGetValue(id, out var acl)) continue;
            var aces = acl.Aces.Where(a => a.Principal.Type == AcePrincipalType.User ? a.Principal.Id == user : groups.Contains(a.Principal.Id)).ToList();
            if (acl.Cut || aces.Count > 0) nodes.Add(new PathNode(id, acl.Cut, aces));
        }
        return Task.FromResult(new AclSlice(nodes));
    }

    public Task<AclSlice> GetPathAcesAsync(IReadOnlyList<Guid> path, CancellationToken ct)
    {
        SliceCalls++;
        return Task.FromResult(new AclSlice(path.Where(id => world.Acls.TryGetValue(id, out var acl) && (acl.Cut || acl.Aces.Count > 0))
            .Select(id => new PathNode(id, world.Acls[id].Cut, world.Acls[id].Aces.ToList())).ToList()));
    }

    public Task<NodeAcl?> GetAsync(Guid node, CancellationToken ct) =>
        Task.FromResult<NodeAcl?>(world.Acls.TryGetValue(node, out var acl)
            ? NodeAcl.Rehydrate(node, world.Get(node).SpaceId, acl.Cut, world.AclVersions.GetValueOrDefault(node), acl.Aces)
            : null);

    public Task<NodeAcl> LockForUpdateAsync(Guid node, Guid space, CancellationToken ct) =>
        Task.FromResult(GetAsync(node, ct).Result ?? NodeAcl.Rehydrate(node, space, false, world.AclVersions.GetValueOrDefault(node), []));

    public Task SaveAsync(NodeAcl acl, CancellationToken ct)
    {
        Saves++;
        world.AclVersions[acl.NodeId] = acl.Version;
        if (acl.IsEmpty && !acl.InheritanceCut) world.Acls.Remove(acl.NodeId);
        else world.Acls[acl.NodeId] = (acl.InheritanceCut, acl.Aces.ToList());
        return Task.CompletedTask;
    }

    public int Saves { get; private set; }
    public Task<int> DeleteByNodesAsync(IReadOnlyCollection<Guid> nodes, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<Guid> ListNodeIdsAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListNodeIdsBySpacePageAsync(Guid space, Guid? after, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> SetSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> DeleteByNodesInSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListNodeIdsPageAsync(Guid? after, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<SharedEntry>> ListSharedWithAsync(Guid user, IReadOnlyCollection<Guid> groups, PageRequest page, CancellationToken ct)
    {
        var after = page.Cursor is null ? Guid.Empty : Guid.Parse(page.Cursor);
        var rows = world.Acls
            .Where(a => a.Value.Aces.Any(e => (e.Allow & DeviceCloud.Authorization.Domain.NodeActions.Read) != 0
                && (e.Principal.Type == AcePrincipalType.User ? e.Principal.Id == user : groups.Contains(e.Principal.Id))))
            .Select(a => a.Key).Where(id => id.CompareTo(after) > 0).OrderBy(id => id).Take(page.Limit + 1).ToList();
        var more = rows.Count > page.Limit;
        var items = rows.Take(page.Limit).Select(id => new SharedEntry(id, world.Get(id).SpaceId)).ToList();
        return Task.FromResult(new Page<SharedEntry>(items, more ? items[^1].NodeId.ToString() : null));
    }
}

internal sealed class InMemoryGroupRepository(AuthorizationWorld world) : IGroupRepository
{
    public int ListCalls { get; private set; }

    public Task<IReadOnlyList<Guid>> ListGroupIdsOfUserAsync(Guid user, CancellationToken ct)
    {
        ListCalls++;
        return Task.FromResult<IReadOnlyList<Guid>>(world.Groups.Where(g => g.Value.Contains(user)).Select(g => g.Key).ToList());
    }

    public Task<UserGroup?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult<UserGroup?>(world.Groups.ContainsKey(id)
            ? UserGroup.Create(id, world.GroupNames.GetValueOrDefault(id) ?? "g-" + id.ToString("N")[..6], null, Guid.Empty, DateTimeOffset.UnixEpoch)
            : null);

    public Task<bool> LockForKeyShareAsync(Guid id, CancellationToken ct) => Task.FromResult(world.Groups.ContainsKey(id));
    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct)
    {
        var rows = world.Groups
            .Select(g => new GroupSummary(g.Key, world.GroupNames.GetValueOrDefault(g.Key, "g-" + g.Key), null, g.Value.Count, DateTimeOffset.UnixEpoch))
            .Where(g => query.NameContains is null || g.Name.Contains(query.NameContains, StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Id).Take(query.Page.Limit).ToList();
        return Task.FromResult(new Page<GroupSummary>(rows, null));
    }
    public Task<IReadOnlyList<Guid>> ListMembersAsync(Guid id, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(world.Groups.TryGetValue(id, out var members) ? members.ToList() : []);
    public Task<UserGroup?> LockForUpdateAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task AddAsync(UserGroup group, CancellationToken ct) => throw new NotSupportedException();
    public Task UpdateAsync(UserGroup group, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> DeleteAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> AddMemberAsync(Guid id, Guid user, Guid by, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> RemoveMemberAsync(Guid id, Guid user, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> CountAcesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> BumpAclVersionsAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryAssignmentRepository(AuthorizationWorld world) : IAdminAssignmentRepository
{
    public int ExistsCalls { get; private set; }

    public Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct)
    {
        ExistsCalls++;
        return Task.FromResult(world.Assignments.Contains((admin, target.Type, target.Id)));
    }

    public Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct) =>
        Task.FromResult(new AdminScope(
            world.Assignments.Where(a => a.Admin == admin && a.Type == AdminTargetType.Space).Select(a => a.Target).ToList(),
            world.Assignments.Where(a => a.Admin == admin && a.Type == AdminTargetType.User).Select(a => a.Target).ToList()));

    public Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(world.Assignments.Where(a => a.Type == target.Type && a.Target == target.Id).Select(a => a.Admin).ToList());

    public Dictionary<(Guid Admin, AdminTargetType Type, Guid Target), AdminAssignmentOrigin> Origins { get; } = [];

    public static readonly DateTimeOffset StoredAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public Task<IReadOnlyList<StoredAssignment>> ListAsync(Guid admin, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StoredAssignment>>(world.Assignments.Where(a => a.Admin == admin).OrderBy(a => a.Type).ThenBy(a => a.Target)
            .Select(a => new StoredAssignment(a.Type, a.Target, StoredAt, Origins.GetValueOrDefault(a, AdminAssignmentOrigin.Manual))).ToList());

    public Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TargetAdminRow>>(world.Assignments.Where(a => a.Type == target.Type && a.Target == target.Id).OrderBy(a => a.Admin)
            .Select(a => new TargetAdminRow(a.Admin, Origins.GetValueOrDefault(a, AdminAssignmentOrigin.Manual))).ToList());

    public Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct)
    {
        var key = (assignment.AdminUserId, assignment.TargetType, assignment.TargetId);
        var created = world.Assignments.Add(key);
        if (created) Origins[key] = assignment.Origin;
        return Task.FromResult(created);
    }

    public Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct) =>
        Task.FromResult(world.Assignments.Remove((admin, target.Type, target.Id)));

    public Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<AssignmentRow>> ListPageAsync(AssignmentRow? after, int take, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryStorageQueries(AuthorizationWorld world) : IStorageQueries
{
    public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => throw new NotSupportedException();
    public int AncestorCalls { get; private set; }

    /// <summary>Runs after each read of the ancestors, with the number of reads so far (to change the tree between two reads).</summary>
    public Action<int>? AfterAncestorRead { get; set; }

    public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) =>
        Task.FromResult(world.Nodes.FirstOrDefault(n => n.Id == nodeId) is { } n
            ? new NodeLocation(n.SpaceId, world.SpaceOwners[n.SpaceId], n.Kind, n.DeviceId, world.TrashedNodes.Contains(n.Id) ? StorageNodeState.Trashed : StorageNodeState.Active)
            : null);

    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct)
    {
        var result = ReadAncestors(nodeId);
        AncestorCalls++;
        AfterAncestorRead?.Invoke(AncestorCalls);
        return Task.FromResult(result);
    }

    private IReadOnlyList<Guid> ReadAncestors(Guid nodeId)
    {
        var path = new List<Guid>();
        for (Guid? current = nodeId; current is { } id && world.Nodes.FirstOrDefault(n => n.Id == id) is { } node; current = node.ParentId)
            path.Add(node.Id);
        return path;
    }

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        var result = nodeIds.Distinct().Select(id => (id, path: ReadAncestors(id))).Where(p => p.path.Count > 0)
            .ToDictionary(p => p.id, p => p.path);
        AncestorCalls++;
        AfterAncestorRead?.Invoke(AncestorCalls);
        return Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(result);
    }

    public async Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, NodeLocation>();
        foreach (var id in nodeIds.Distinct())
            if (await GetNodeLocationAsync(id, ct) is { } location)
                result[id] = location;
        return result;
    }

    public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) =>
        Task.FromResult(ReadAncestors(nodeId).Any(roots.Contains));

    public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(world.Nodes.Where(n => n.DeviceId == deviceId).Select(n => n.Id).ToList());

    public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct)
    {
        ScopeQueries++;
        return Task.FromResult<IReadOnlyList<Guid>>(world.SpaceOwners.Where(s => ownerUserIds.Contains(s.Value) && !world.DeletingSpaces.Contains(s.Key)).Select(s => s.Key).Order().ToList());
    }

    public int ScopeQueries { get; private set; }

    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(world.Nodes.Where(n => nodeIds.Contains(n.Id)).ToDictionary(n => n.Id, n => n.Name));

    public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(world.SpaceInfo.TryGetValue(spaceId, out var info)
            ? new StorageSpaceSummary(spaceId, world.SpaceOwners[spaceId], info.Name, info.Root, world.DeletingSpaces.Contains(spaceId) ? StorageSpaceState.Deleting : StorageSpaceState.Active)
            : null);
}

internal sealed class InMemoryIdentityQueries(AuthorizationWorld world) : IIdentityQueries
{
    public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(world.Roles.TryGetValue(userId, out var role)
            ? new IdentityUserSummary(userId, world.NameOf(userId), "User", role, world.InactiveUsers.Contains(userId) ? IdentityUserStatus.Deactivated : IdentityUserStatus.Active, null)
            : null);

    public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(world.Roles.ContainsKey(userId));

    public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
    public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IdentityUserSummary>>(world.Roles
            .Select(r => new IdentityUserSummary(r.Key, world.NameOf(r.Key), "User " + world.NameOf(r.Key), r.Value,
                world.InactiveUsers.Contains(r.Key) ? IdentityUserStatus.Deactivated : IdentityUserStatus.Active, null))
            .Where(u => filter.Status is null || u.Status == filter.Status).OrderBy(u => u.UserName).Skip(filter.Skip).Take(filter.Take).ToList());

    public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
}
