using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>Resolves the Space of a Node with <see cref="IStorageQueries.GetNodeLocationAsync"/>.</summary>
public sealed class StorageQueriesSpaceResolver(IStorageQueries queries) : IAuditSpaceResolver
{
    public async Task<Guid?> ResolveSpaceAsync(Guid nodeId, CancellationToken ct) =>
        (await queries.GetNodeLocationAsync(nodeId, ct))?.SpaceId;
}
