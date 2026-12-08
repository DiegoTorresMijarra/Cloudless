using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// A Space created by an <c>admin</c> is assigned to them (authorization.md 7.5, issue 0081): the assignment targets the Space, has origin
/// <c>created_by_admin</c>, is audited and published, so the admin keeps administering it even if the superadmin later gives it to another user.
/// Idempotent (a repeated event creates nothing). A lost event is not reconciled: the superadmin assigns by hand.
/// </summary>
public sealed class SpaceCreatedHandler(
    IIdentityQueries identity,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time) : IStorageEventHandler<SpaceCreated>
{
    public async Task HandleAsync(SpaceCreated @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.CreatedByUserId is not { } creator)
            return;
        if (await identity.GetUserSummaryAsync(creator, ct) is not { Role: GlobalRole.Admin } admin)
            return;

        var assignment = AdminAssignment.Create(admin.Id, AccessRole.Admin, AdminTargetType.Space, @event.SpaceId, null, AdminAssignmentOrigin.CreatedByAdmin);
        var created = await unitOfWork.ExecuteAsync(token => assignments.AddAsync(assignment, token), ct);
        cache.Clear();
        if (!created)
            return;

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(admin.Id), AuthorizationAuditActions.AdminAssignmentCreated,
            AuditOutcome.Succeeded, null, admin.Id,
            new Dictionary<string, string>
            {
                ["targetType"] = "space",
                ["targetId"] = @event.SpaceId.ToString(),
                ["origin"] = AssignmentOrigins.CreatedByAdmin,
            }, null), ct);
        await events.PublishAsync(new AdminAssignmentChanged(admin.Id, "space", @event.SpaceId, true, AssignmentOrigins.CreatedByAdmin), ct);
    }
}
