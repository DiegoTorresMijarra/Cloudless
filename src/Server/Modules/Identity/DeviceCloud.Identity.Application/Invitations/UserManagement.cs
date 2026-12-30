using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Invitations;

/// <summary>A user as the administration detail screen shows it: no credential data, only whether the account is locked and how much the user has linked.</summary>
public sealed record UserDetail(Guid Id, string UserName, string DisplayName, string Role, string Status, bool Locked, DateTimeOffset? LockoutEndsAt,
    DateTimeOffset CreatedAt, DateTimeOffset? ActivatedAt, Guid? CreatedByUserId, int ActiveDevices, int ActiveTokens);

public sealed record ListUsersFilter(string? Role = null, string? Status = null, string? Search = null);

public sealed record ListUsersResult(IReadOnlyList<UserSummary>? Users, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

public sealed record GetUserResult(UserDetail? User, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>Outcome of a use case that returns nothing but success or an error code.</summary>
public sealed record UserCommandResult(string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

internal static class UserManagementSupport
{
    /// <summary>Upper bound of one listing; this is a household server, not a paged directory.</summary>
    public const int MaxListed = 10_000;

    /// <summary>
    /// Serializes every change that depends on the count of Active superadmins (change of role, deactivation), so two superadmins
    /// cannot demote or deactivate each other at the same time and leave none. The server is a single process (ADR-0002).
    /// </summary>
    public static readonly SemaphoreSlim SuperadminGate = new(1, 1);

    /// <summary>The actor as the database has them now (defense in depth): <c>null</c> unless Active.</summary>
    public static async Task<User?> ActiveActorAsync(IUserRepository users, Guid actorUserId, CancellationToken ct) =>
        await users.GetAsync(new UserId(actorUserId), ct) is { Status: UserStatus.Active } actor ? actor : null;

    /// <summary>
    /// The «assigned» condition of the policy (issue 0080): only for an <c>admin</c> acting on someone else it asks <see cref="IAdministrationScope"/>
    /// (the interactive session is the one the use case runs in); any other actor, or the actor themselves, is not judged by it.
    /// </summary>
    public static async Task<bool> IsAssignedAsync(IAdministrationScope scope, User actor, UserId target, CancellationToken ct)
    {
        if (actor.Role != GlobalRole.Admin || actor.Id == target)
            return true;
        var principal = new CurrentPrincipal(PrincipalType.User, actor.Id.Value, actor.Id.Value, ToContracts(actor.Role), null, null, SessionKind.Pwa);
        return await scope.CanManageUserAsync(principal, target.Value, ct);
    }

    public static bool IsAdminOrAbove(User actor) => actor.Role is GlobalRole.Admin or GlobalRole.Superadmin;

    public static ContractsRole ToContracts(GlobalRole role) => role switch
    {
        GlobalRole.Superadmin => ContractsRole.Superadmin,
        GlobalRole.Admin => ContractsRole.Admin,
        _ => ContractsRole.User,
    };

    public static bool TryParseStatus(string? value, out UserStatus status)
    {
        status = UserStatus.Active;
        return value is { Length: > 0 } && value.All(char.IsLetter) && Enum.TryParse(value, ignoreCase: true, out status) && Enum.IsDefined(status);
    }
}

/// <summary>Use case <c>ListUsers</c>: every user with role and status (no credential data) for an Active <c>admin</c> or <c>superadmin</c>.</summary>
public sealed class ListUsers(IUserRepository users, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "user.list";

    public async Task<ListUsersResult> ExecuteAsync(Guid actorUserId, ListUsersFilter filter, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null || !UserManagementSupport.IsAdminOrAbove(actor))
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, null, sourceAddress, ct);
            return new ListUsersResult(null, IdentityErrorCodes.InsufficientRole);
        }

        GlobalRole? role = null;
        if (!string.IsNullOrEmpty(filter.Role))
        {
            if (!RoleNames.TryParse(filter.Role.ToLowerInvariant(), out var parsed))
                return new ListUsersResult(null, IdentityErrorCodes.InvalidRole);
            role = parsed;
        }

        UserStatus? status = null;
        if (!string.IsNullOrEmpty(filter.Status))
        {
            if (!UserManagementSupport.TryParseStatus(filter.Status, out var parsed))
                return new ListUsersResult(null, IdentityErrorCodes.InvalidStatus);
            status = parsed;
        }

        var search = string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim();
        var found = await users.ListAsync(new UserQuery(role, status, 0, UserManagementSupport.MaxListed, search), ct);
        if (actor.Role == GlobalRole.Admin)
        {
            // An admin sees only the users assigned to them (issue 0080); the superadmin sees all.
            var assigned = (await scope.GetScopeAsync(actor.Id.Value, ct)).UserIds.ToHashSet();
            found = [.. found.Where(u => assigned.Contains(u.Id.Value))];
        }

        var now = clock.GetUtcNow();
        return new ListUsersResult([.. found.Select(u => UserSummary.From(u, now))], null);
    }
}

/// <summary>Use case <c>GetUser</c>: the detail of one user, with the lock state and the number of active Devices and usable Tokens.</summary>
public sealed class GetUser(IUserRepository users, IDeviceRepository devices, ITokenStore tokens, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "user.get";

    public async Task<GetUserResult> ExecuteAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null || !UserManagementSupport.IsAdminOrAbove(actor))
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new GetUserResult(null, IdentityErrorCodes.InsufficientRole);
        }

        var user = await users.GetAsync(new UserId(userId), ct);
        if (user is null)
            return new GetUserResult(null, IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(user.Id, user.Role, user.Status), UserOperation.View, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, user.Id, ct));
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new GetUserResult(null, decision.DeniedCode);
        }

        var now = clock.GetUtcNow();
        var activeDevices = (await devices.ListByUserAsync(user.Id, includeRevoked: false, ct)).Count(d => d.Status == DeviceStatus.Active);
        var usableTokens = (await tokens.ListAsync(new TokenQuery(user.Id, false, 0, UserManagementSupport.MaxListed), ct)).Count(t => t.IsUsable(now));
        var locked = user.IsLockedOut(now);
        return new GetUserResult(new UserDetail(user.Id.Value, user.UserName.Value, user.DisplayName, RoleNames.Name(user.Role),
            user.Status.ToString().ToLowerInvariant(), locked, locked ? user.LockoutEndsAt : null, user.CreatedAt, user.ActivatedAt,
            user.CreatedByUserId?.Value, activeDevices, usableTokens), null);
    }
}

/// <summary>
/// Use case <c>UpdateUserProfile</c>: anyone edits their own profile; a <c>superadmin</c> edits anyone; an <c>admin</c> only users
/// with role <c>user</c> (<see cref="UserManagementPolicy"/>, provisional rule Q19).
/// </summary>
public sealed class UpdateUserProfile(IUserRepository users, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "user.update_profile";

    public async Task<UserCommandResult> ExecuteAsync(Guid actorUserId, Guid userId, string? displayName, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(IdentityErrorCodes.InsufficientRole);
        }

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
        {
            // A plain user must not learn which ids exist: for them a missing target looks like a target they cannot manage.
            return new UserCommandResult(actor.Role == GlobalRole.User ? IdentityErrorCodes.UserNotManageable : IdentityErrorCodes.UserNotFound);
        }

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.UpdateProfile, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, target.Id, ct));
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(decision.DeniedCode);
        }

        try
        {
            target.UpdateProfile(displayName ?? "");
            await users.UpdateAsync(target, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.InvalidDisplayName)
        {
            return new UserCommandResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new UserCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        return new UserCommandResult(null);
    }
}

/// <summary>
/// Use case <c>ChangeUserRole</c> (<c>superadmin</c> only). The policy protects the last Active superadmin and forbids changing
/// one's own role. A change of role regenerates the SecurityStamp (which already invalidates the Pwa and OAuthClient Sessions) and
/// those Sessions are also revoked explicitly; Devices and Tokens stay, their effective role is read from the user on every request.
/// </summary>
public sealed class ChangeUserRole(IUserRepository users, IIdentityProvider provider, IIdentityEventPublisher events, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "user.change_role";

    public async Task<UserCommandResult> ExecuteAsync(Guid actorUserId, Guid userId, string? role, string? sourceAddress, CancellationToken ct)
    {
        await UserManagementSupport.SuperadminGate.WaitAsync(ct);
        try
        {
            return await RunAsync(actorUserId, userId, role, sourceAddress, ct);
        }
        finally
        {
            UserManagementSupport.SuperadminGate.Release();
        }
    }

    private async Task<UserCommandResult> RunAsync(Guid actorUserId, Guid userId, string? role, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is not { Role: GlobalRole.Superadmin })
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(IdentityErrorCodes.InsufficientRole);
        }

        if (!RoleNames.TryParse(role, out var newRole))
            return new UserCommandResult(IdentityErrorCodes.InvalidRole);

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
            return new UserCommandResult(IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.ChangeRole,
            await users.CountActiveByRoleAsync(GlobalRole.Superadmin, ct), newRole);
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(decision.DeniedCode);
        }

        var oldRole = target.Role;
        if (oldRole == newRole)
            return new UserCommandResult(null);

        try
        {
            target.ChangeRole(newRole);
            await users.UpdateAsync(target, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new UserCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        var principal = AuditPrincipal.User(actor.Id.Value);
        var now = clock.GetUtcNow();
        try
        {
            await provider.RevokeSessionsAsync(new SessionQuery { UserId = target.Id, Kinds = [SessionKind.Pwa, SessionKind.OAuthClient] }, CancellationToken.None);
        }
        catch (Exception)
        {
            // The new stamp already invalidates those Sessions on their next use; the failure is audited, not fatal.
            await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                target.Id.Value, new Dictionary<string, string> { ["reason"] = "role_changed" }, sourceAddress), CancellationToken.None);
        }

        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.UserRoleChanged, AuditOutcome.Succeeded, null, target.Id.Value,
            new Dictionary<string, string> { ["oldRole"] = RoleNames.Name(oldRole), ["newRole"] = RoleNames.Name(newRole) }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new UserRoleChanged(target.Id.Value, UserManagementSupport.ToContracts(oldRole),
            UserManagementSupport.ToContracts(newRole), actor.Id.Value), CancellationToken.None);
        return new UserCommandResult(null);
    }
}
