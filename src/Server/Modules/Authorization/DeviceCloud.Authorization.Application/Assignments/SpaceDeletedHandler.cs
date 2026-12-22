using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Storage.Contracts;

#pragma warning disable CS9113 // skeleton
namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>A deleted Space loses its ACLs and the assignments that target it (authorization.md 7.9, issue 0091). Idempotent.</summary>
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
        var target = AssignmentTarget.Space(@event.SpaceId);
        var removed = await unitOfWork.ExecuteAsync(async token =>
        {
            var admins = await assignments.ListByTargetAsync(target, token);
            await acls.DeleteBySpaceAsync(@event.SpaceId, token);
            await assignments.RemoveAllForTargetAsync(target, token);
            return admins.Select(a => new AssignmentRow(a.AdminUserId, AdminTargetType.Space, @event.SpaceId)).ToList();
        }, ct);
        cache.Clear();
        await AssignmentRemovals.NotifyAsync(audit, events, time, removed, AssignmentOrigins.SpaceDeleted, ct);
    }
}
