using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Storage.Contracts;

#pragma warning disable CS9113 // skeleton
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

    public Task HandleAsync(NodeMoved @event, CancellationToken ct) => Task.CompletedTask;
}
