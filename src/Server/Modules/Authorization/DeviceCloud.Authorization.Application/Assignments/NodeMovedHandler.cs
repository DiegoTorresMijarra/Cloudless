using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// A move between Spaces takes the <c>SpaceId</c> of the subtree's NodeAcl rows with it (authorization.md 7.9, issue 0144). The Space written is the one
/// the Node has <i>now</i>, never the event's <see cref="NodeMoved.NewSpaceId"/>: events may arrive out of order. Idempotent.
/// </summary>
public sealed class NodeMovedHandler(
    INodeAclRepository acls,
    IStorageQueries storage,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache) : IStorageEventHandler<NodeMoved>
{
    public int BatchSize { get; init; } = 500;

    public async Task HandleAsync(NodeMoved @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.OldSpaceId == @event.NewSpaceId)
            return;
        var changed = 0;
        Guid? cursor = null;
        while (true)
        {
            var page = await storage.ListSubtreeNodeIdsAsync(@event.NodeId, cursor, BatchSize, ct);
            if (page.Count == 0)
                break;
            cursor = page[^1];
            var locations = await storage.GetNodeLocationsManyAsync(page, ct);
            changed += await unitOfWork.ExecuteAsync(token => AclSpaces.CorrectAsync(acls, locations, token), ct);
            if (page.Count < BatchSize)
                break;
        }
        if (changed > 0)
            cache.Clear();
    }
}
