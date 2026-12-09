using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>Purged Nodes lose their ACL, ACEs included (authorization.md 7.9, issue 0091). Idempotent: deleting by key twice changes nothing.</summary>
public sealed class NodePurgedHandler(INodeAclRepository acls, IAuthorizationUnitOfWork unitOfWork, IAuthorizationRequestCache cache) : IStorageEventHandler<NodePurged>
{
    public async Task HandleAsync(NodePurged @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.NodeIds.Count == 0)
            return;
        await unitOfWork.ExecuteAsync(async token => await acls.DeleteByNodesAsync(@event.NodeIds, token), ct);
        cache.Clear();
    }
}
