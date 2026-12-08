using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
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
    }

    public InMemoryStorageQueries Storage { get; }
    public InMemoryAclRepository Acls { get; }
    public InMemoryGroupRepository Groups { get; }
    public InMemoryAssignmentRepository Assignments { get; }
    public AuthorizationRequestCache Cache { get; }
    public CapturingAuditLog Audit { get; } = new();
    public AuthorizationService Service { get; }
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

    public Task<NodeAcl?> GetAsync(Guid node, CancellationToken ct) => throw new NotSupportedException();
    public Task<NodeAcl> LockForUpdateAsync(Guid node, Guid space, CancellationToken ct) => throw new NotSupportedException();
    public Task SaveAsync(NodeAcl acl, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> DeleteByNodesAsync(IReadOnlyCollection<Guid> nodes, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> DeleteBySpaceAsync(Guid space, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<Guid> ListNodeIdsAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<SharedEntry>> ListSharedWithAsync(Guid user, IReadOnlyCollection<Guid> groups, PageRequest page, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryGroupRepository(AuthorizationWorld world) : IGroupRepository
{
    public int ListCalls { get; private set; }

    public Task<IReadOnlyList<Guid>> ListGroupIdsOfUserAsync(Guid user, CancellationToken ct)
    {
        ListCalls++;
        return Task.FromResult<IReadOnlyList<Guid>>(world.Groups.Where(g => g.Value.Contains(user)).Select(g => g.Key).ToList());
    }

    public Task<UserGroup?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) => throw new NotSupportedException();
    public Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListMembersAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task<UserGroup?> LockForUpdateAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task AddAsync(UserGroup group, CancellationToken ct) => throw new NotSupportedException();
    public Task UpdateAsync(UserGroup group, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> DeleteAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> AddMemberAsync(Guid id, Guid user, Guid by, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> RemoveMemberAsync(Guid id, Guid user, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> CountAcesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryAssignmentRepository(AuthorizationWorld world) : IAdminAssignmentRepository
{
    public int ExistsCalls { get; private set; }

    public Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct)
    {
        ExistsCalls++;
        return Task.FromResult(world.Assignments.Contains((admin, target.Type, target.Id)));
    }

    public Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryStorageQueries(AuthorizationWorld world) : IStorageQueries
{
    public int AncestorCalls { get; private set; }

    /// <summary>Runs after each read of the ancestors, with the number of reads so far (to change the tree between two reads).</summary>
    public Action<int>? AfterAncestorRead { get; set; }

    public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) =>
        Task.FromResult(world.Nodes.FirstOrDefault(n => n.Id == nodeId) is { } n
            ? new NodeLocation(n.SpaceId, world.SpaceOwners[n.SpaceId], n.Kind, n.DeviceId, StorageNodeState.Active)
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

    public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) =>
        Task.FromResult(ReadAncestors(nodeId).Any(roots.Contains));

    public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(world.Nodes.Where(n => n.DeviceId == deviceId).Select(n => n.Id).ToList());

    public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class InMemoryIdentityQueries(AuthorizationWorld world) : IIdentityQueries
{
    public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(world.Roles.TryGetValue(userId, out var role)
            ? new IdentityUserSummary(userId, "u" + userId.ToString("N")[..6], "User", role, IdentityUserStatus.Active, null)
            : null);

    public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(world.Roles.ContainsKey(userId));

    public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
}
