using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Authorization.Application.Groups;

/// <summary>
/// Use cases of the flat user groups (issue 0083). Only the superadmin and admins act; a user-role caller gets <c>insufficient_role</c>.
/// An admin manages the groups whose <c>ManagedByAdminUserId</c> is itself and adds only users it administers; the superadmin manages all.
/// Mutations lock the group row (so a concurrent delete is seen), commit, then audit, publish and clear the request cache: audit and events
/// stay outside the transaction so a serialization retry cannot duplicate them. Every 403 is audited as <c>authorization.access.denied</c>.
/// </summary>
public sealed class GroupService(
    IGroupRepository groups,
    IIdentityQueries identity,
    IAdministrationScope scope,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time)
{
    private const int MaxPageSize = 200;

    public async Task<GroupResult<GroupCreatedView>> CreateGroupAsync(CurrentPrincipal actor, string? name, Guid? managedByAdminUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyIfNotAdministratorAsync(actor, "group.create", actor.UserId, ct) is { } denied)
            return GroupResult<GroupCreatedView>.Fail(denied);

        Guid? manager;
        if (actor.Role == GlobalRole.Admin)
        {
            if (managedByAdminUserId is { } other && other != actor.UserId)
                return GroupResult<GroupCreatedView>.Fail(await DenyAsync(actor, "group.create", other, GroupErrors.GroupNotManageable, ct));
            manager = actor.UserId;
        }
        else if (managedByAdminUserId is { } wanted)
        {
            var summary = await identity.GetUserSummaryAsync(wanted, ct);
            if (summary is null)
                return GroupResult<GroupCreatedView>.Fail(AssignmentErrors.UserNotFound);
            if (summary.Role != GlobalRole.Admin)
                return GroupResult<GroupCreatedView>.Fail(AssignmentErrors.NotAnAdmin);
            manager = wanted;
        }
        else
        {
            manager = null;
        }

        UserGroup group;
        try
        {
            group = UserGroup.Create(Guid.NewGuid(), name ?? string.Empty, manager, actor.UserId, time.GetUtcNow());
            await unitOfWork.ExecuteAsync(async token =>
            {
                await groups.AddAsync(group, token);
                return true;
            }, ct);
        }
        catch (AuthorizationDomainException e)
        {
            return GroupResult<GroupCreatedView>.Fail(e.Code);
        }

        cache.Clear();
        await RecordAsync(actor, AuthorizationAuditActions.GroupCreated, group.Id,
            new Dictionary<string, string> { ["name"] = group.Name, ["managedByAdminUserId"] = manager?.ToString() ?? string.Empty }, ct);
        return GroupResult<GroupCreatedView>.Ok(new GroupCreatedView(group.Id, group.Name, group.ManagedByAdminUserId));
    }

    public async Task<GroupResult<bool>> RenameGroupAsync(CurrentPrincipal actor, Guid groupId, string? name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await GateAsync(actor, "group.rename", groupId, ct) is { } failure)
            return GroupResult<bool>.Fail(failure);

        string? oldName = null;
        try
        {
            var found = await unitOfWork.ExecuteAsync(async token =>
            {
                var locked = await groups.LockForUpdateAsync(groupId, token);
                if (locked is null)
                    return false;
                oldName = locked.Name;
                var renamed = UserGroup.Rehydrate(locked.Id, name ?? string.Empty, locked.ManagedByAdminUserId,
                    locked.CreatedAt ?? time.GetUtcNow(), locked.CreatedByUserId ?? actor.UserId, locked.RowVersion);
                await groups.UpdateAsync(renamed, token);
                return true;
            }, ct);
            if (!found)
                return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        }
        catch (AuthorizationDomainException e)
        {
            return GroupResult<bool>.Fail(e.Code);
        }
        catch (AuthorizationConcurrencyException)
        {
            return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        }

        cache.Clear();
        await RecordAsync(actor, AuthorizationAuditActions.GroupRenamed, groupId,
            new Dictionary<string, string> { ["oldName"] = oldName ?? string.Empty, ["name"] = UserGroup.NormalizeName(name) }, ct);
        return GroupResult<bool>.Ok(true);
    }

    /// <summary>Without <paramref name="confirm"/> a group with ACEs is not deleted: <c>confirmation_required</c> carries the ACE count.</summary>
    public async Task<GroupResult<int>> DeleteGroupAsync(CurrentPrincipal actor, Guid groupId, bool confirm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await GateAsync(actor, "group.delete", groupId, ct) is { } failure)
            return GroupResult<int>.Fail(failure);

        var outcome = await unitOfWork.ExecuteAsync(async token =>
        {
            if (await groups.LockForUpdateAsync(groupId, token) is null)
                return (Found: false, Aces: 0, Deleted: false);
            var aces = await groups.CountAcesAsync(groupId, token);
            if (aces > 0 && !confirm)
                return (Found: true, Aces: aces, Deleted: false);
            // The ACLs that lose an ACE change their version before the cascade: a PUT with the previous If-Match is a 412 (7.4).
            await groups.BumpAclVersionsAsync(groupId, token);
            return (Found: true, Aces: await groups.DeleteAsync(groupId, token), Deleted: true);
        }, ct);

        if (!outcome.Found)
            return GroupResult<int>.Fail(GroupErrors.GroupNotFound);
        if (!outcome.Deleted)
            return GroupResult<int>.Fail(GroupErrors.ConfirmationRequired, outcome.Aces);

        cache.Clear();
        await RecordAsync(actor, AuthorizationAuditActions.GroupDeleted, groupId,
            new Dictionary<string, string> { ["aceCount"] = outcome.Aces.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct);
        await events.PublishAsync(new GroupDeleted(groupId), ct);
        return GroupResult<int>.Ok(outcome.Aces);
    }

    public async Task<GroupResult<Page<GroupSummary>>> ListGroupsAsync(CurrentPrincipal actor, string? q, string? cursor, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyIfNotAdministratorAsync(actor, "group.list", actor.UserId, ct) is { } denied)
            return GroupResult<Page<GroupSummary>>.Fail(denied);

        if (cursor is not null && !Guid.TryParse(cursor, out _))
            return GroupResult<Page<GroupSummary>>.Fail(GroupErrors.InvalidCursor);
        var validCursor = cursor;
        var query = new GroupQuery(
            actor.Role == GlobalRole.Admin ? actor.UserId : null,
            new PageRequest(validCursor, Math.Clamp(limit, 1, MaxPageSize)),
            string.IsNullOrWhiteSpace(q) ? null : q.Trim());
        var page = await unitOfWork.ReadSnapshotAsync(token => groups.ListAsync(query, token), ct);
        return GroupResult<Page<GroupSummary>>.Ok(page);
    }

    public async Task<GroupResult<GroupDetailView>> GetGroupAsync(CurrentPrincipal actor, Guid groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await DenyIfNotAdministratorAsync(actor, "group.get", groupId, ct) is { } denied)
            return GroupResult<GroupDetailView>.Fail(denied);

        var group = await groups.GetAsync(groupId, ct);
        if (group is null)
            return GroupResult<GroupDetailView>.Fail(GroupErrors.GroupNotFound);
        if (!CanManage(actor, group))
            return GroupResult<GroupDetailView>.Fail(await DenyAsync(actor, "group.get", groupId, GroupErrors.GroupNotManageable, ct));

        var memberIds = await unitOfWork.ReadSnapshotAsync(token => groups.ListMembersAsync(groupId, token), ct);
        var members = new List<GroupMemberView>();
        foreach (var id in memberIds)
        {
            var summary = await identity.GetUserSummaryAsync(id, ct);
            members.Add(new GroupMemberView(id, summary?.UserName ?? id.ToString(), summary?.DisplayName ?? string.Empty));
        }

        return GroupResult<GroupDetailView>.Ok(new GroupDetailView(group.Id, group.Name, group.ManagedByAdminUserId,
            members.OrderBy(m => m.UserName, StringComparer.Ordinal).ThenBy(m => m.UserId).ToList()));
    }

    /// <summary>Idempotent: <c>Value</c> is true when a membership was created (and only then audited and published).</summary>
    public async Task<GroupResult<bool>> AddGroupMemberAsync(CurrentPrincipal actor, Guid groupId, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        const string operation = "group.add_member";
        if (await DenyIfNotAdministratorAsync(actor, operation, userId, ct) is { } denied)
            return GroupResult<bool>.Fail(denied);
        if (actor.UserId == userId)
            return GroupResult<bool>.Fail(await DenyAsync(actor, operation, userId, GroupErrors.CannotAddSelf, ct));

        var group = await groups.GetAsync(groupId, ct);
        if (group is null)
            return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        if (!CanManage(actor, group))
            return GroupResult<bool>.Fail(await DenyAsync(actor, operation, groupId, GroupErrors.GroupNotManageable, ct));

        // An admin cannot tell an unknown user from an unassigned one, so the scope check comes first.
        if (actor.Role == GlobalRole.Admin && !await scope.CanManageUserAsync(actor, userId, ct))
            return GroupResult<bool>.Fail(await DenyAsync(actor, operation, userId, GroupErrors.UserNotManageable, ct));
        var user = await identity.GetUserSummaryAsync(userId, ct);
        if (user is null)
            return GroupResult<bool>.Fail(AssignmentErrors.UserNotFound);
        if (user.Status != IdentityUserStatus.Active)
            return GroupResult<bool>.Fail(GroupErrors.UserNotActive);

        var now = time.GetUtcNow();
        var added = await unitOfWork.ExecuteAsync(async token =>
        {
            if (await groups.LockForUpdateAsync(groupId, token) is null)
                return (Found: false, Added: false);
            return (Found: true, Added: await groups.AddMemberAsync(groupId, userId, actor.UserId, now, token));
        }, ct);

        if (!added.Found)
            return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        cache.Clear();
        if (added.Added)
        {
            await RecordAsync(actor, AuthorizationAuditActions.GroupMemberAdded, userId,
                new Dictionary<string, string> { ["groupId"] = groupId.ToString() }, ct);
            await events.PublishAsync(new GroupMembershipChanged(groupId, userId, true), ct);
        }

        return GroupResult<bool>.Ok(added.Added);
    }

    /// <summary>Idempotent: <c>Value</c> is true when a membership was removed. An admin removes any member of its own groups.</summary>
    public async Task<GroupResult<bool>> RemoveGroupMemberAsync(CurrentPrincipal actor, Guid groupId, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        const string operation = "group.remove_member";
        if (await DenyIfNotAdministratorAsync(actor, operation, userId, ct) is { } denied)
            return GroupResult<bool>.Fail(denied);
        if (actor.UserId == userId)
            return GroupResult<bool>.Fail(await DenyAsync(actor, operation, userId, GroupErrors.CannotRemoveSelf, ct));

        var group = await groups.GetAsync(groupId, ct);
        if (group is null)
            return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        if (!CanManage(actor, group))
            return GroupResult<bool>.Fail(await DenyAsync(actor, operation, groupId, GroupErrors.GroupNotManageable, ct));

        var removed = await unitOfWork.ExecuteAsync(async token =>
        {
            if (await groups.LockForUpdateAsync(groupId, token) is null)
                return (Found: false, Removed: false);
            return (Found: true, Removed: await groups.RemoveMemberAsync(groupId, userId, token));
        }, ct);

        if (!removed.Found)
            return GroupResult<bool>.Fail(GroupErrors.GroupNotFound);
        cache.Clear();
        if (removed.Removed)
        {
            await RecordAsync(actor, AuthorizationAuditActions.GroupMemberRemoved, userId,
                new Dictionary<string, string> { ["groupId"] = groupId.ToString() }, ct);
            await events.PublishAsync(new GroupMembershipChanged(groupId, userId, false), ct);
        }

        return GroupResult<bool>.Ok(removed.Removed);
    }

    private static bool CanManage(CurrentPrincipal actor, UserGroup group) =>
        actor.Role == GlobalRole.Superadmin || (actor.Role == GlobalRole.Admin && group.ManagedByAdminUserId == actor.UserId);

    /// <summary>Role gate, then existence and manageability of the group; null when the caller may proceed.</summary>
    private async Task<string?> GateAsync(CurrentPrincipal actor, string operation, Guid groupId, CancellationToken ct)
    {
        if (await DenyIfNotAdministratorAsync(actor, operation, groupId, ct) is { } denied)
            return denied;
        var group = await groups.GetAsync(groupId, ct);
        if (group is null)
            return GroupErrors.GroupNotFound;
        return CanManage(actor, group) ? null : await DenyAsync(actor, operation, groupId, GroupErrors.GroupNotManageable, ct);
    }

    private async Task<string?> DenyIfNotAdministratorAsync(CurrentPrincipal actor, string operation, Guid targetId, CancellationToken ct)
    {
        if (!(actor.Type == PrincipalType.User && actor.SessionKind == SessionKind.Pwa))
            return await DenyAsync(actor, operation, targetId, AssignmentErrors.InteractiveSessionRequired, ct);
        return actor.Role is GlobalRole.Superadmin or GlobalRole.Admin
            ? null
            : await DenyAsync(actor, operation, targetId, AssignmentErrors.InsufficientRole, ct);
    }

    /// <summary>Audits <c>authorization.access.denied</c> and returns <paramref name="reason"/> (the error code).</summary>
    private async Task<string> DenyAsync(CurrentPrincipal actor, string operation, Guid targetId, string reason, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), AuthorizationAuditActions.AccessDenied, AuditOutcome.Denied, null, targetId,
            new Dictionary<string, string> { ["operation"] = operation, ["reason"] = reason }, null), ct);
        return reason;
    }

    private Task RecordAsync(CurrentPrincipal actor, string action, Guid targetId, IReadOnlyDictionary<string, string> details, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), action, AuditOutcome.Succeeded, null, targetId, details, null), ct);

    private static AuditPrincipal PrincipalOf(CurrentPrincipal actor) => actor.Type switch
    {
        PrincipalType.Device => AuditPrincipal.Device(actor.PrincipalId, actor.UserId),
        PrincipalType.Token => AuditPrincipal.Token(actor.PrincipalId, actor.UserId),
        _ => AuditPrincipal.User(actor.UserId),
    };
}
