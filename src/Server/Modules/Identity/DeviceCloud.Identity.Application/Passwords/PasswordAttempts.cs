using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Passwords;

/// <summary>
/// What every use case that checks a password does with the outcome (login, password change, reauthentication): one counter, one
/// lockout and one rehash rule (identity.md 2.3 and 9).
/// </summary>
internal static class PasswordAttempts
{
    /// <summary>One atomic UPDATE … RETURNING: concurrent failures all count and only one of them locks.</summary>
    public static Task<FailedLoginOutcome> RegisterFailureAsync(IUserLockoutStore lockout, IIdentitySettings settings, UserId userId,
        DateTimeOffset now, CancellationToken ct) =>
        lockout.RegisterFailedLoginAsync(userId, now, settings.Current.LockoutDuration, ct);

    /// <summary>The audit of the failure that locked the account.</summary>
    public static Task RecordLockedAsync(IAuditLog audit, UserId userId, DateTimeOffset now, string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(now, AuditPrincipal.System, IdentityAuditActions.UserLocked, AuditOutcome.Succeeded,
            null, userId.Value, new Dictionary<string, string> { ["scope"] = "account" }, sourceAddress), ct);

    /// <summary>
    /// Records the success only while the stored hash is still the verified one, in the same statement, so a password changed or reset
    /// meanwhile wins. A concurrent login may have rehashed the same password: the new hash is then verified and the attempt repeated.
    /// </summary>
    public static async Task<VerifiedAttempt> RegisterSuccessAsync(IUserRepository users, IUserLockoutStore lockout, IPasswordHasher hasher,
        UserCredential credential, PasswordVerification verification, string password, DateTimeOffset now, CancellationToken ct)
    {
        const int maxAttempts = 3;
        for (var i = 0; i < maxAttempts; i++)
        {
            var verified = credential.Secret;
            if (await lockout.TryRegisterSuccessfulLoginAsync(credential.UserId, verified, now, ct))
                return new VerifiedAttempt(VerifiedOutcome.Registered, credential, verification);

            var current = await users.GetPasswordCredentialAsync(credential.UserId, ct);
            if (current is null)
                return new VerifiedAttempt(VerifiedOutcome.PasswordReplaced, credential, verification);
            if (current.Secret == verified)
                return new VerifiedAttempt(VerifiedOutcome.Refused, current, verification); // the account, not the password
            credential = current;
            verification = hasher.Verify(password, credential.Secret);
            if (verification == PasswordVerification.Failed)
                return new VerifiedAttempt(VerifiedOutcome.PasswordReplaced, credential, verification);
        }
        return new VerifiedAttempt(VerifiedOutcome.Refused, credential, verification);
    }

    /// <summary>
    /// Marks the credential used and rewrites its hash when its parameters are old. The rewrite is discarded if the stored hash is no
    /// longer the verified one, so it never brings back a password changed or reset meanwhile.
    /// </summary>
    public static async Task RegisterUseAsync(IUserRepository users, IPasswordHasher hasher, UserCredential credential,
        PasswordVerification verification, string password, DateTimeOffset now, CancellationToken ct)
    {
        credential.MarkUsed(now);
        if (verification != PasswordVerification.SucceededRehashNeeded)
        {
            await users.SavePasswordCredentialAsync(credential, ct); // only LastUsedAt is modified, so only it is written
            return;
        }
        var verified = credential.Secret;
        credential.ReplacePassword(hasher.Hash(password));
        await users.TryReplacePasswordSecretAsync(credential, verified, ct);
    }
}

internal enum VerifiedOutcome
{
    Registered,
    /// <summary>The account is not Active or is locked now.</summary>
    Refused,
    /// <summary>The password that was verified is no longer the user's.</summary>
    PasswordReplaced,
}

/// <summary>The credential and verification the success was recorded with: they differ from the first ones after a concurrent rehash.</summary>
internal sealed record VerifiedAttempt(VerifiedOutcome Outcome, UserCredential Credential, PasswordVerification Verification);
