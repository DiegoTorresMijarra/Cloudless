using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Invitations;

/// <summary>
/// Use case <c>DeactivateUser</c> (identity.md 6.9, issue 0033). In one module transaction the user becomes Deactivated (new
/// SecurityStamp), their Devices and Tokens are revoked and their pending Invitations and Device link codes invalidated; then every
/// Session of the user (Pwa, Device, OAuthClient) is revoked in the provider, the deactivation is audited and the events go out.
/// A failure of the provider does not undo the deactivation: the stamp and the status check already refuse those Sessions.
/// </summary>
public sealed class DeactivateUser(IUserRepository users, IUserDeactivationStore store, IIdentityProvider provider, IIdentityEventPublisher events,
    IAuditLog audit, TimeProvider clock, IAdministrationScope scope, IClientGrantRepository grants)
{
    private const string Operation = "user.deactivate";

    public async Task<UserCommandResult> ExecuteAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        // Shared with ChangeUserRole: the "last superadmin" count and the change that depends on it must not interleave.
        await UserManagementSupport.SuperadminGate.WaitAsync(ct);
        try
        {
            return await RunAsync(actorUserId, userId, sourceAddress, ct);
        }
        finally
        {
            UserManagementSupport.SuperadminGate.Release();
        }
    }

    private async Task<UserCommandResult> RunAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null || !UserManagementSupport.IsAdminOrAbove(actor))
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(IdentityErrorCodes.InsufficientRole);
        }

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
            return new UserCommandResult(IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.Deactivate,
            await users.CountActiveByRoleAsync(GlobalRole.Superadmin, ct),
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, target.Id, ct));
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(decision.DeniedCode);
        }

        var now = clock.GetUtcNow();
        UserDeactivationOutcome outcome;
        try
        {
            target.Deactivate(actor.Id, now);
            outcome = await store.SaveDeactivationAsync(target, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.UserNotActive)
        {
            return new UserCommandResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new UserCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        // The change is committed: a cancellation from here on must not lose its audit, its events or its result.
        var principal = AuditPrincipal.User(actor.Id.Value);
        int? revokedSessions = null;
        try
        {
            // No kind filter: Pwa, Device and OAuthClient Sessions of the user all go (Device Sessions do not depend on the stamp).
            revokedSessions = await provider.RevokeSessionsAsync(new SessionQuery { UserId = target.Id }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The user is already Deactivated with a new stamp: every Session and Token is refused on its next use anyway.
            await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                target.Id.Value, new Dictionary<string, string> { ["reason"] = "user_deactivated" }, sourceAddress), CancellationToken.None);
        }

        var details = new Dictionary<string, string>
        {
            ["revokedDevices"] = outcome.RevokedDevices.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["revokedApiCredentials"] = outcome.RevokedTokens.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (revokedSessions is { } sessions)
            details["revokedSessions"] = sessions.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.UserDeactivated, AuditOutcome.Succeeded, null, target.Id.Value,
            details, sourceAddress), CancellationToken.None);

        await events.PublishAsync(new UserDeactivated(target.Id.Value, actor.Id.Value), CancellationToken.None);
        foreach (var device in outcome.RevokedDevices)
            await events.PublishAsync(new DeviceRevoked(device.Value, target.Id.Value), CancellationToken.None);
        foreach (var token in outcome.RevokedTokens)
            await events.PublishAsync(new TokenRevoked(token.Value, target.Id.Value), CancellationToken.None);
        foreach (var grant in outcome.RevokedGrants)
        {
            var clientId = (await grants.GetAsync(grant, CancellationToken.None))?.ClientId;
            if (clientId is null) continue;
            await ClientGrantAudit.RevokedAsync(audit, clock, principal, grant, "user_deactivated", sourceAddress, CancellationToken.None);
            await events.PublishAsync(new ClientGrantRevoked(grant.Value, target.Id.Value, clientId), CancellationToken.None);
        }
        return new UserCommandResult(null);
    }
}

/// <summary>
/// Use case <c>ReactivateUser</c> (identity.md 6.9, issue 0033): the user goes back to Active if they have a password, or to
/// PendingActivation if they never activated their account. Revoked Devices and Tokens stay revoked; nothing is reissued.
/// </summary>
public sealed class ReactivateUser(IUserRepository users, IIdentityEventPublisher events, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "user.reactivate";

    public async Task<UserCommandResult> ExecuteAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null || !UserManagementSupport.IsAdminOrAbove(actor))
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(IdentityErrorCodes.InsufficientRole);
        }

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
            return new UserCommandResult(IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.Reactivate, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, target.Id, ct));
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(decision.DeniedCode);
        }

        try
        {
            var hasPassword = await users.GetPasswordCredentialAsync(target.Id, ct) is not null;
            target.Reactivate(hasPassword);
            await users.UpdateAsync(target, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.UserNotDeactivated)
        {
            return new UserCommandResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new UserCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        // The change is committed: a cancellation from here on must not lose its audit, its events or its result.
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.UserReactivated,
            AuditOutcome.Succeeded, null, target.Id.Value,
            new Dictionary<string, string> { ["status"] = target.Status.ToString().ToLowerInvariant() }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new UserReactivated(target.Id.Value), CancellationToken.None);
        return new UserCommandResult(null);
    }
}
