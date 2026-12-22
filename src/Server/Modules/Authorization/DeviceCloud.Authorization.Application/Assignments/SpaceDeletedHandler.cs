using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// A deleted Space loses its ACLs and the assignments that target it (authorization.md 7.9, issue 0091). A row recorded in the Space whose Node now lives
/// in another one (its <c>NodeMoved</c> has not been handled) is kept and corrected: the recorded <c>SpaceId</c> alone never deletes it (issue 0144).
/// Idempotent.
/// </summary>
public sealed class SpaceDeletedHandler(
    INodeAclRepository acls,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time,
    IStorageQueries storage) : IStorageEventHandler<SpaceDeleted>
{
    public int BatchSize { get; init; } = 500;

    public async Task HandleAsync(SpaceDeleted @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        await RemoveAclsAsync(@event.SpaceId, ct);
        var target = AssignmentTarget.Space(@event.SpaceId);
        var removed = await unitOfWork.ExecuteAsync(async token =>
        {
            var admins = await assignments.ListByTargetAsync(target, token);
            await assignments.RemoveAllForTargetAsync(target, token);
            return admins.Select(a => new AssignmentRow(a.AdminUserId, AdminTargetType.Space, @event.SpaceId)).ToList();
        }, ct);
        cache.Clear();
        await AssignmentRemovals.NotifyAsync(audit, events, time, removed, AssignmentOrigins.SpaceDeleted, ct);
    }

    private async Task RemoveAclsAsync(Guid space, CancellationToken ct)
    {
        Guid? after = null;
        while (true)
        {
            var page = await acls.ListNodeIdsBySpacePageAsync(space, after, BatchSize, ct);
            if (page.Count == 0)
                return;
            after = page[^1];
            // Only an answer without the Node means it is gone; a failed read throws and deletes nothing.
            var locations = await storage.GetNodeLocationsManyAsync(page, ct);
            var doomed = page.Where(id => !locations.TryGetValue(id, out var location) || location.SpaceId == space).ToList();
            await unitOfWork.ExecuteAsync(async token =>
            {
                await acls.DeleteByNodesInSpaceAsync(space, doomed, token);
                return await AclSpaces.CorrectAsync(acls, locations.Where(l => l.Value.SpaceId != space), token);
            }, ct);
            if (page.Count < BatchSize)
                return;
        }
    }
}
