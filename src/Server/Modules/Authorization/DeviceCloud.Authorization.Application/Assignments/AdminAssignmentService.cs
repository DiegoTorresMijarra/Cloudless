using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>
/// Use cases of the admin assignments (issue 0079): <c>AssignToAdmin</c>, <c>UnassignFromAdmin</c>, <c>ListAdminAssignments</c>, <c>ListAdminsOf</c>.
/// Only the superadmin changes or lists them; the interactive-session rule (a user in a Pwa Session) is checked by the adapter's filter and again here as defence in depth. Every mutation clears the request cache
/// after the commit so the same request authorizes with the new assignments.
/// </summary>
public sealed class AdminAssignmentService(
    IIdentityQueries identity,
    IStorageQueries storage,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time)
{
    /// <summary>Idempotent: <c>Value</c> is true when a row was created (and only then audited and published).</summary>
    public async Task<AssignmentResult<bool>> AssignToAdminAsync(CurrentPrincipal actor, Guid adminUserId, AssignmentTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyUnlessAsync(actor, GlobalRole.Superadmin, "assign_to_admin", adminUserId, ct) is { } denied)
            return AssignmentResult<bool>.Fail(denied);

        var admin = await identity.GetUserSummaryAsync(adminUserId, ct);
        if (admin is null)
            return AssignmentResult<bool>.Fail(AssignmentErrors.UserNotFound);

        AccessRole? targetUserRole = null;
        if (target.Type == AdminTargetType.Space)
        {
            var space = await storage.GetSpaceSummaryAsync(target.Id, ct);
            if (space is null)
                return AssignmentResult<bool>.Fail(AssignmentErrors.SpaceNotFound);
            if (space.State == StorageSpaceState.Deleting)
                return AssignmentResult<bool>.Fail(AssignmentErrors.SpaceDeleting);
        }
        else
        {
            var user = await identity.GetUserSummaryAsync(target.Id, ct);
            if (user is null)
                return AssignmentResult<bool>.Fail(AssignmentErrors.UserNotFound);
            targetUserRole = (AccessRole)(int)user.Role;
        }

        AdminAssignment assignment;
        try
        {
            assignment = AdminAssignment.Create(adminUserId, (AccessRole)(int)admin.Role, target.Type, target.Id, targetUserRole,
                AdminAssignmentOrigin.Manual, null, actor.UserId);
        }
        catch (AuthorizationDomainException e)
        {
            return AssignmentResult<bool>.Fail(e.Code);
        }

        var created = await unitOfWork.ExecuteAsync(token => assignments.AddAsync(assignment, token), ct);
        cache.Clear();
        if (created)
            await NotifyAsync(actor, AuthorizationAuditActions.AdminAssignmentCreated, adminUserId, target, true, ct);
        return AssignmentResult<bool>.Ok(created);
    }

    /// <summary>
    /// A Space that the admin reaches through its owner (the owner has role <c>user</c> and is assigned to the admin) is not removed as a Space
    /// assignment, with or without an explicit row: <c>space_reachable_via_user</c> (Q53).
    /// </summary>
    public async Task<AssignmentResult<bool>> UnassignFromAdminAsync(CurrentPrincipal actor, Guid adminUserId, AssignmentTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyUnlessAsync(actor, GlobalRole.Superadmin, "unassign_from_admin", adminUserId, ct) is { } denied)
            return AssignmentResult<bool>.Fail(denied);

        if (target.Type == AdminTargetType.Space && await storage.GetSpaceSummaryAsync(target.Id, ct) is { } space
            && await identity.GetUserSummaryAsync(space.OwnerUserId, ct) is { Role: GlobalRole.User }
            && await assignments.ExistsAsync(adminUserId, AssignmentTarget.User(space.OwnerUserId), ct))
            return AssignmentResult<bool>.Fail(AssignmentErrors.SpaceReachableViaUser, space.OwnerUserId);

        var removed = await unitOfWork.ExecuteAsync(token => assignments.RemoveAsync(adminUserId, target, token), ct);
        cache.Clear();
        if (!removed)
            return AssignmentResult<bool>.Fail(AssignmentErrors.AssignmentNotFound);

        await NotifyAsync(actor, AuthorizationAuditActions.AdminAssignmentRemoved, adminUserId, target, false, ct);
        return AssignmentResult<bool>.Ok(true);
    }

    public async Task<AssignmentResult<AdminAssignmentsView>> ListAdminAssignmentsAsync(CurrentPrincipal actor, Guid adminUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyUnlessAsync(actor, GlobalRole.Superadmin, "list_admin_assignments", adminUserId, ct) is { } denied)
            return AssignmentResult<AdminAssignmentsView>.Fail(denied);

        var admin = await identity.GetUserSummaryAsync(adminUserId, ct);
        if (admin is null)
            return AssignmentResult<AdminAssignmentsView>.Fail(AssignmentErrors.UserNotFound);
        if (admin.Role != GlobalRole.Admin)
            return AssignmentResult<AdminAssignmentsView>.Fail(AssignmentErrors.NotAnAdmin);
        return AssignmentResult<AdminAssignmentsView>.Ok(await BuildViewAsync(adminUserId, ct));
    }

    /// <summary><c>GET /api/me/assignments</c>: the scope of the calling admin (any other role is denied).</summary>
    public async Task<AssignmentResult<AdminAssignmentsView>> ListMyAssignmentsAsync(CurrentPrincipal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyUnlessAsync(actor, GlobalRole.Admin, "list_my_assignments", actor.UserId, ct) is { } denied)
            return AssignmentResult<AdminAssignmentsView>.Fail(denied);
        return AssignmentResult<AdminAssignmentsView>.Ok(await BuildViewAsync(actor.UserId, ct));
    }

    public async Task<AssignmentResult<IReadOnlyList<AdminOfView>>> ListAdminsOfAsync(CurrentPrincipal actor, AssignmentTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyUnlessAsync(actor, GlobalRole.Superadmin, "list_admins_of", target.Id, ct) is { } denied)
            return AssignmentResult<IReadOnlyList<AdminOfView>>.Fail(denied);

        var rows = await unitOfWork.ReadSnapshotAsync(token => assignments.ListByTargetAsync(target, token), ct);
        var views = new List<AdminOfView>();
        foreach (var row in rows)
        {
            var name = (await identity.GetUserSummaryAsync(row.AdminUserId, ct))?.UserName ?? row.AdminUserId.ToString();
            views.Add(new AdminOfView(row.AdminUserId, name, OriginName(row.Origin)));
        }
        return AssignmentResult<IReadOnlyList<AdminOfView>>.Ok(views.OrderBy(v => v.UserName, StringComparer.Ordinal).ToList());
    }

    private async Task<AdminAssignmentsView> BuildViewAsync(Guid adminUserId, CancellationToken ct)
    {
        var stored = await unitOfWork.ReadSnapshotAsync(token => assignments.ListAsync(adminUserId, token), ct);

        var users = new List<AssignedUserView>();
        var activeUserIds = new List<Guid>();
        foreach (var row in stored.Where(r => r.TargetType == AdminTargetType.User))
        {
            if (await identity.GetUserSummaryAsync(row.TargetId, ct) is not { } user)
                continue;
            users.Add(new AssignedUserView(user.Id, user.UserName, OriginName(row.Origin), row.AssignedAt));
            if (user.Role == GlobalRole.User)
                activeUserIds.Add(user.Id);
        }

        var spaces = new List<AssignedSpaceView>();
        var explicitIds = new HashSet<Guid>();
        foreach (var row in stored.Where(r => r.TargetType == AdminTargetType.Space))
        {
            if (await storage.GetSpaceSummaryAsync(row.TargetId, ct) is not { State: StorageSpaceState.Active } space)
                continue;
            explicitIds.Add(space.SpaceId);
            spaces.Add(new AssignedSpaceView(space.SpaceId, space.Name, OriginName(row.Origin), row.AssignedAt, null));
        }

        foreach (var spaceId in await storage.ListSpaceIdsOwnedByAsync(activeUserIds, ct))
        {
            if (explicitIds.Contains(spaceId) || await storage.GetSpaceSummaryAsync(spaceId, ct) is not { } space)
                continue;
            spaces.Add(new AssignedSpaceView(space.SpaceId, space.Name, AssignmentOrigins.OwnerAssigned, null, space.OwnerUserId));
        }

        return new AdminAssignmentsView(
            spaces.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.SpaceId).ToList(),
            users.OrderBy(u => u.UserName, StringComparer.Ordinal).ToList());
    }

    private async Task NotifyAsync(CurrentPrincipal actor, string action, Guid adminUserId, AssignmentTarget target, bool assigned, CancellationToken ct)
    {
        var targetType = target.Type == AdminTargetType.Space ? "space" : "user";
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(actor.UserId), action, AuditOutcome.Succeeded, null, adminUserId,
            new Dictionary<string, string>
            {
                ["targetType"] = targetType,
                ["targetId"] = target.Id.ToString(),
                ["origin"] = AssignmentOrigins.Manual,
            }, null), ct);
        await events.PublishAsync(new AdminAssignmentChanged(adminUserId, targetType, target.Id, assigned, AssignmentOrigins.Manual), ct);
    }

    /// <summary>Null if <paramref name="actor"/> has the role; otherwise audits <c>authorization.access.denied</c> and returns the error code.</summary>
    private async Task<string?> DenyUnlessAsync(CurrentPrincipal actor, GlobalRole required, string operation, Guid targetId, CancellationToken ct)
    {
        var interactive = actor.Type == PrincipalType.User && actor.SessionKind == SessionKind.Pwa;
        if (interactive && actor.Role == required)
            return null;
        var code = !interactive ? AssignmentErrors.InteractiveSessionRequired
            : required == GlobalRole.Superadmin ? AssignmentErrors.SuperadminRequired : AssignmentErrors.InsufficientRole;
        var principal = actor.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(actor.PrincipalId, actor.UserId),
            PrincipalType.Token => AuditPrincipal.Token(actor.PrincipalId, actor.UserId),
            _ => AuditPrincipal.User(actor.UserId),
        };
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), principal, AuthorizationAuditActions.AccessDenied, AuditOutcome.Denied, null, targetId,
            new Dictionary<string, string> { ["operation"] = operation, ["reason"] = code }, null), ct);
        return code;
    }

    private static string OriginName(AdminAssignmentOrigin origin) =>
        origin == AdminAssignmentOrigin.CreatedByAdmin ? AssignmentOrigins.CreatedByAdmin : AssignmentOrigins.Manual;
}
