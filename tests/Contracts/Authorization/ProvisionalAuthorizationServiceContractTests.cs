using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>The provisional policy of E2 (issue 0049) over in-memory <see cref="IStorageQueries"/> and <see cref="IIdentityQueries"/>.</summary>
public sealed class ProvisionalAuthorizationServiceContractTests : AuthorizationServiceContractTests
{
    protected override Task<IAuthorizationService> CreateAsync(AuthorizationWorld world) =>
        Task.FromResult<IAuthorizationService>(new ProvisionalAuthorizationService(new InMemoryStorageQueries(world), new InMemoryIdentityQueries(world)));
}

internal sealed class InMemoryStorageQueries(AuthorizationWorld world) : IStorageQueries
{
    public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) =>
        Task.FromResult(world.Nodes.FirstOrDefault(n => n.Id == nodeId) is { } n
            ? new NodeLocation(n.SpaceId, world.SpaceOwners[n.SpaceId], n.Kind, n.DeviceId, StorageNodeState.Active)
            : null);

    public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct)
    {
        var path = new List<Guid>();
        for (Guid? current = nodeId; current is { } id && world.Nodes.FirstOrDefault(n => n.Id == id) is { } node; current = node.ParentId)
            path.Add(node.Id);
        return Task.FromResult<IReadOnlyList<Guid>>(path);
    }

    public async Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) =>
        (await GetAncestorIdsAsync(nodeId, ct)).Any(roots.Contains);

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
