using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// Interactive password login (identity.md 6 and 9). Every failure answers the same <see cref="GrantDenialReason.InvalidCredentials"/>
/// and does one Argon2id verification (against a dummy hash when there is nothing to verify), so neither the answer nor the time
/// tells whether the user exists, is pending, deactivated or locked. The real reason goes to the audit only.
/// </summary>
public sealed class AuthenticatePassword(
    IUserRepository users,
    IUserLockoutStore lockout,
    IPasswordHasher hasher,
    IIdentitySettings settings,
    IAuditLog audit,
    TimeProvider clock)
{
    private static readonly GrantDecision Denial = new GrantDecision.Denied(GrantDenialReason.InvalidCredentials);

    public async Task<GrantDecision> ExecuteAsync(PasswordLogin login, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        User? user = null;
        if (UserName.TryCreate(login.UserName, out var userName))
            user = await users.FindByUserNameAsync(userName.Normalized, ct);
        // Read before verifying: a reset or role change from here on regenerates it and leaves the cookie worthless.
        var stamp = user?.SecurityStamp;

        // Pending users have no credential: they verify against the dummy hash like an unknown name.
        var credential = user is null ? null : await users.GetPasswordCredentialAsync(user.Id, ct);
        var verification = hasher.Verify(login.Password ?? "", credential?.Secret ?? hasher.DummyHash);
        var passwordOk = credential is not null && verification != PasswordVerification.Failed;

        if (user is null)
            return await FailAsync(login, null, "unknown_user", now, ct);
        if (user.Status == UserStatus.PendingActivation)
            return await FailAsync(login, user, "pending", now, ct);
        if (user.Status == UserStatus.Deactivated)
            return await FailAsync(login, user, "deactivated", now, ct);
        if (user.IsLockedOut(now))
            return await FailAsync(login, user, "locked", now, ct);

        if (!passwordOk)
        {
            var outcome = await PasswordAttempts.RegisterFailureAsync(lockout, settings, user.Id, now, ct);
            await FailAsync(login, user, outcome == FailedLoginOutcome.NotCounted ? "locked" : "bad_password", now, ct);
            if (outcome == FailedLoginOutcome.LockedNow)
                await PasswordAttempts.RecordLockedAsync(audit, user.Id, now, login.SourceAddress, ct);
            return Denial;
        }

        // Conditional on the user being Active and not locked now: a lockout that got there first wins over the right password.
        var attempt = await PasswordAttempts.RegisterSuccessAsync(users, lockout, hasher, credential!, verification, login.Password!, now, ct);
        if (attempt.Outcome == VerifiedOutcome.Refused)
            return await FailAsync(login, user, "locked", now, ct);
        // Answered like a wrong password, but it was right when it was sent: no failure is counted.
        if (attempt.Outcome == VerifiedOutcome.PasswordReplaced)
            return await FailAsync(login, user, "bad_password", now, ct);

        await PasswordAttempts.RegisterUseAsync(users, hasher, attempt.Credential, attempt.Verification, login.Password!, now, ct);

        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.Anonymous, IdentityAuditActions.LoginSucceeded, AuditOutcome.Succeeded,
            null, user.Id.Value, new Dictionary<string, string>(), login.SourceAddress), ct);
        return new GrantDecision.Granted(new SessionSubject(user.Id, user.Role, SessionKind.Pwa, null, login.ClientId, stamp!)
        {
            CredentialVersion = ValidateSession.VersionOf(attempt.Credential),
        });
    }

    private async Task<GrantDecision> FailAsync(PasswordLogin login, User? user, string reason, DateTimeOffset now, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.Anonymous, IdentityAuditActions.LoginFailed, AuditOutcome.Failed,
            null, user?.Id.Value, new Dictionary<string, string> { ["reason"] = reason }, login.SourceAddress), ct);
        return Denial;
    }
}
