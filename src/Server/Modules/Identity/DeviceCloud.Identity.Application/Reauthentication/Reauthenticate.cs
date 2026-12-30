using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Reauthentication;

/// <summary>Result of <see cref="Reauthenticate"/>: the proof (shown once) or an error code.</summary>
public sealed record ReauthenticationResult(string? ErrorCode, string? Proof = null, DateTimeOffset? ExpiresAt = null, int? RetryAfterSeconds = null)
{
    public bool Succeeded => ErrorCode is null;
}

/// <summary>
/// Use case <c>Reauthenticate</c> (identity.md 15.10; issue 0303): the user types the password again and gets a single-use proof bound to
/// the Session, a purpose and an object. Failures count towards the same lockout as the login; a locked account is refused without
/// verifying the password. Whether the object exists is not checked here but by who consumes the proof.
/// </summary>
public sealed class Reauthenticate(IUserRepository users, IUserLockoutStore lockout, IPasswordHasher hasher, ISecretGenerator secrets,
    IReauthenticationProofRepository proofs, CheckInteractiveSession interactive, IIdentitySettings settings, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "session.reauthenticate";

    public async Task<ReauthenticationResult> ExecuteAsync(CurrentPrincipal principal, string? password, string? purpose, Guid? targetId,
        string? sourceAddress, CancellationToken ct)
    {
        var session = await interactive.ExecuteAsync(principal, Operation, sourceAddress, ct);
        if (session is not null)
            return new ReauthenticationResult(session);
        if (purpose != ReauthenticationProof.ApprovalPurpose)
            return new ReauthenticationResult(IdentityErrorCodes.InvalidPurpose);
        if (targetId is not { } target || target == Guid.Empty)
            return new ReauthenticationResult(IdentityErrorCodes.InvalidRequest);

        var now = clock.GetUtcNow();
        var user = await users.GetAsync(new UserId(principal.UserId), ct);
        var credential = user is null ? null : await users.GetPasswordCredentialAsync(user.Id, ct);
        if (user is not { Status: UserStatus.Active } || credential is null || principal.SessionId is not { } sessionId)
            return new ReauthenticationResult(IdentityErrorCodes.InvalidCurrentPassword);

        var attempt = new Attempt(user.Id, purpose, target, sourceAddress, now);
        if (user.IsLockedOut(now))
            return await LockedAsync(attempt, user.LockoutEndsAt, ct);

        var verification = hasher.Verify(password ?? "", credential.Secret);
        if (verification == PasswordVerification.Failed)
        {
            var outcome = await PasswordAttempts.RegisterFailureAsync(lockout, settings, user.Id, now, ct);
            if (outcome == FailedLoginOutcome.NotCounted)
                return await RefusedAsync(attempt, ct);
            await RecordAsync(attempt, IdentityAuditActions.ReauthenticationFailed, AuditOutcome.Failed, "bad_password", ct);
            if (outcome == FailedLoginOutcome.LockedNow)
                await PasswordAttempts.RecordLockedAsync(audit, user.Id, now, sourceAddress, ct);
            return new ReauthenticationResult(IdentityErrorCodes.InvalidCurrentPassword);
        }

        // Conditional on the account being active and not locked now: a concurrent lockout or deactivation wins over the right password.
        var verified = await PasswordAttempts.RegisterSuccessAsync(users, lockout, hasher, credential, verification, password!, now, ct);
        if (verified.Outcome == VerifiedOutcome.Refused)
            return await RefusedAsync(attempt, ct);
        if (verified.Outcome == VerifiedOutcome.PasswordReplaced)
        {
            await RecordAsync(attempt, IdentityAuditActions.ReauthenticationFailed, AuditOutcome.Failed, "bad_password", ct);
            return new ReauthenticationResult(IdentityErrorCodes.InvalidCurrentPassword);
        }
        await PasswordAttempts.RegisterUseAsync(users, hasher, verified.Credential, verified.Verification, password!, now, ct);

        var proof = secrets.NewReauthenticationProof();
        var stored = ReauthenticationProof.Issue(user.Id, new SessionId(sessionId), purpose, target, secrets.HashToken(proof), now,
            settings.Current.ReauthenticationProofLifetime);
        await proofs.AddAsync(stored, ct);
        await RecordAsync(attempt, IdentityAuditActions.ReauthenticationSucceeded, AuditOutcome.Succeeded, null, ct);
        return new ReauthenticationResult(null, proof, stored.ExpiresAt);
    }

    private sealed record Attempt(UserId UserId, string Purpose, Guid TargetId, string? SourceAddress, DateTimeOffset Now);

    /// <summary>A concurrent change made the conditional update refuse the attempt: reread the user to tell which.</summary>
    private async Task<ReauthenticationResult> RefusedAsync(Attempt attempt, CancellationToken ct)
    {
        var current = await users.GetAsync(attempt.UserId, ct);
        return current is { Status: UserStatus.Active }
            ? await LockedAsync(attempt, current.LockoutEndsAt, ct)
            : new ReauthenticationResult(IdentityErrorCodes.InvalidCurrentPassword);
    }

    private async Task<ReauthenticationResult> LockedAsync(Attempt attempt, DateTimeOffset? lockoutEndsAt, CancellationToken ct)
    {
        await RecordAsync(attempt, IdentityAuditActions.ReauthenticationFailed, AuditOutcome.Failed, "locked", ct);
        var remaining = lockoutEndsAt is { } ends && ends > attempt.Now ? ends - attempt.Now : settings.Current.LockoutDuration;
        return new ReauthenticationResult(IdentityErrorCodes.AccountLocked, RetryAfterSeconds: (int)Math.Ceiling(remaining.TotalSeconds));
    }

    private Task RecordAsync(Attempt attempt, string action, AuditOutcome outcome, string? reason, CancellationToken ct)
    {
        var details = new Dictionary<string, string> { ["purpose"] = attempt.Purpose, ["targetId"] = attempt.TargetId.ToString() };
        if (reason is not null) details["reason"] = reason;
        return audit.RecordAsync(new AuditRecord(attempt.Now, AuditPrincipal.User(attempt.UserId.Value), action, outcome, null,
            attempt.UserId.Value, details, attempt.SourceAddress), ct);
    }
}
