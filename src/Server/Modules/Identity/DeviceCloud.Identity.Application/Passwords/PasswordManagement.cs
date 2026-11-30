using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Application.Passwords;

public sealed record ChangePasswordResult(string? ErrorCode, IReadOnlyList<string> Reasons)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>ChangeOwnPassword</c> (identity.md 5; issue 0027). The current password is verified first and a failure counts towards the
/// lockout like a failed login; a locked account is refused even with the right password. The new credential is stored without
/// regenerating the SecurityStamp, so the current Session stays valid; the other <c>Pwa</c> and <c>OAuthClient</c> Sessions of the user are
/// revoked (Devices and Tokens are independent credentials and stay). If that revocation fails the password is already changed:
/// the failure is audited and answered as <c>session_revocation_failed</c>.
/// </summary>
public sealed class ChangeOwnPassword(IUserRepository users, IPasswordPolicyValidator passwordPolicy, IPasswordHasher hasher, IIdentityProvider provider,
    IIdentitySettings settings, IAuditLog audit, TimeProvider clock)
{
    public async Task<ChangePasswordResult> ExecuteAsync(Guid userId, Guid? currentSessionId, string? currentPassword, string? newPassword,
        string? sourceAddress, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var user = await users.GetAsync(new UserId(userId), ct);
        var credential = user is null ? null : await users.GetPasswordCredentialAsync(user.Id, ct);
        var verification = hasher.Verify(currentPassword ?? "", credential?.Secret ?? hasher.DummyHash);
        if (user is not { Status: UserStatus.Active } || credential is null || user.IsLockedOut(now))
            return Failed(IdentityErrorCodes.InvalidCurrentPassword);

        try
        {
            if (verification == PasswordVerification.Failed)
            {
                var lockedNow = user.RegisterFailedLogin(now, settings.Current.LockoutDuration);
                await users.UpdateAsync(user, ct);
                if (lockedNow)
                    await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.System, IdentityAuditActions.UserLocked, AuditOutcome.Succeeded,
                        null, user.Id.Value, new Dictionary<string, string> { ["scope"] = "account" }, sourceAddress), ct);
                return Failed(IdentityErrorCodes.InvalidCurrentPassword);
            }

            var outcome = passwordPolicy.Validate(newPassword, user.UserName.Value);
            if (!outcome.IsValid)
                return new ChangePasswordResult(IdentityErrorCodes.PasswordPolicyViolation, outcome.Reasons);

            user.RegisterSuccessfulLogin();
            await users.UpdateAsync(user, ct);
            credential.ReplacePassword(hasher.Hash(outcome.Normalized!));
            await users.SavePasswordCredentialAsync(credential, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return Failed(IdentityErrorCodes.ConcurrentUpdate);
        }

        var principal = AuditPrincipal.User(user.Id.Value);
        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.PasswordChanged, AuditOutcome.Succeeded, null, user.Id.Value,
            new Dictionary<string, string> { ["via"] = "own_change" }, sourceAddress), ct);

        try
        {
            await provider.RevokeSessionsAsync(new SessionQuery
            {
                UserId = user.Id,
                Kinds = [SessionKind.Pwa, SessionKind.OAuthClient],
                ExceptSessionId = currentSessionId is { } current ? new SessionId(current) : null,
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                user.Id.Value, new Dictionary<string, string> { ["reason"] = "password_changed" }, sourceAddress), ct);
            return Failed(IdentityErrorCodes.SessionRevocationFailed);
        }

        return new ChangePasswordResult(null, []);
    }

    private static ChangePasswordResult Failed(string code) => new(code, []);
}

/// <summary>
/// Use case <c>IssuePasswordReset</c>: a link (Invitation with <c>PasswordReset</c> purpose) for an Active user, shown once. An <c>admin</c>
/// only manages users with role <c>user</c> (<see cref="UserManagementPolicy"/>); accepting the link is <see cref="AcceptInvitation"/>.
/// </summary>
public sealed class IssuePasswordReset(IUserRepository users, InvitationIssuer issuer, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "password.reset";

    public async Task<ReissueInvitationResult> ExecuteAsync(Guid actorUserId, Guid userId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null || !UserManagementSupport.IsAdminOrAbove(actor))
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, userId, sourceAddress, ct);
            return new ReissueInvitationResult(null, IdentityErrorCodes.InsufficientRole);
        }

        var target = await users.GetAsync(new UserId(userId), ct);
        if (target is null)
            return new ReissueInvitationResult(null, IdentityErrorCodes.UserNotFound);

        var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.IssuePasswordReset, activeSuperadminCount: 0);
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new ReissueInvitationResult(null, decision.DeniedCode);
        }

        if (target.Status != UserStatus.Active)
            return new ReissueInvitationResult(null, IdentityErrorCodes.UserNotActive);

        var link = await issuer.IssueAsync(target, InvitationPurpose.PasswordReset, actor.Id, ct);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.PasswordResetIssued,
            AuditOutcome.Succeeded, null, target.Id.Value, new Dictionary<string, string> { ["expiresAt"] = link.ExpiresAt.ToString("O") }, sourceAddress), ct);
        return new ReissueInvitationResult(link, null);
    }
}

/// <summary>Use case <c>UnlockUser</c>: ends the lockout and zeroes the failure counter of an account (account scope; the Internet pairs of 0073 are out of scope).</summary>
public sealed class UnlockUser(IUserRepository users, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "user.unlock";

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
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.Unlock, activeSuperadminCount: 0);
        if (!decision.IsAllowed)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, decision.DeniedCode!, Operation, userId, sourceAddress, ct);
            return new UserCommandResult(decision.DeniedCode);
        }

        try
        {
            target.Unlock();
            await users.UpdateAsync(target, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new UserCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.UserUnlocked,
            AuditOutcome.Succeeded, null, target.Id.Value, new Dictionary<string, string>(), sourceAddress), ct);
        return new UserCommandResult(null);
    }
}
