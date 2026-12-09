using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// A user that stops being <c>admin</c> loses their assignments and one that stops being <c>user</c> loses the assignments that target them
/// (authorization.md 7.9, issue 0091). Idempotent.
/// </summary>
public sealed class UserRoleChangedHandler(
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time) : IIdentityEventHandler<UserRoleChanged>
{
    public async Task HandleAsync(UserRoleChanged @event, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var losesAdmin = @event.OldRole == GlobalRole.Admin && @event.NewRole != GlobalRole.Admin;
        var losesUser = @event.OldRole == GlobalRole.User && @event.NewRole != GlobalRole.User;
        if (!losesAdmin && !losesUser)
            return;

        var removed = await unitOfWork.ExecuteAsync(async token =>
        {
            var rows = new List<AssignmentRow>();
            if (losesAdmin)
            {
                foreach (var a in await assignments.ListAsync(@event.UserId, token))
                    rows.Add(new AssignmentRow(@event.UserId, a.TargetType, a.TargetId));
                await assignments.RemoveAllOfAdminAsync(@event.UserId, token);
            }
            if (losesUser)
            {
                var target = AssignmentTarget.User(@event.UserId);
                foreach (var a in await assignments.ListByTargetAsync(target, token))
                    rows.Add(new AssignmentRow(a.AdminUserId, AdminTargetType.User, @event.UserId));
                await assignments.RemoveAllForTargetAsync(target, token);
            }
            return rows;
        }, ct);
        cache.Clear();
        await AssignmentRemovals.NotifyAsync(audit, events, time, removed, AssignmentOrigins.RoleChanged, ct);
    }
}
