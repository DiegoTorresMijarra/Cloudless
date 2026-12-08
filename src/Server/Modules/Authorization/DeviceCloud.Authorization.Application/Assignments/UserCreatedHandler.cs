using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// An <c>admin</c> that creates a user with role <c>user</c> is assigned to them automatically (authorization.md 7.5, Q52): the assignment has
/// origin <c>created_by_admin</c>, is audited and published. Idempotent (a repeated event creates nothing). Like every handler of an in-process
/// event, a lost event is not reconciled: the superadmin assigns by hand.
/// </summary>
public sealed class UserCreatedHandler(
    IIdentityQueries identity,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time) : IIdentityEventHandler<UserCreated>
{
    public async Task HandleAsync(UserCreated @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Role != GlobalRole.User || @event.CreatedBy is not { } creator)
            return;
        if (await identity.GetUserSummaryAsync(creator, ct) is not { Role: GlobalRole.Admin } admin)
            return;

        var assignment = AdminAssignment.Create(admin.Id, AccessRole.Admin, AdminTargetType.User, @event.UserId, AccessRole.User,
            AdminAssignmentOrigin.CreatedByAdmin);
        var created = await unitOfWork.ExecuteAsync(token => assignments.AddAsync(assignment, token), ct);
        cache.Clear();
        if (!created)
            return;

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(admin.Id), AuthorizationAuditActions.AdminAssignmentCreated,
            AuditOutcome.Succeeded, null, admin.Id,
            new Dictionary<string, string>
            {
                ["targetType"] = "user",
                ["targetId"] = @event.UserId.ToString(),
                ["origin"] = AssignmentOrigins.CreatedByAdmin,
            }, null), ct);
        await events.PublishAsync(new AdminAssignmentChanged(admin.Id, "user", @event.UserId, true, AssignmentOrigins.CreatedByAdmin), ct);
    }
}
