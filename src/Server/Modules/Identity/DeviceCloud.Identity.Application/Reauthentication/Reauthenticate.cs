using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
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

/// <summary>Use case <c>Reauthenticate</c> (identity.md 15.10; issue 0303).</summary>
public sealed class Reauthenticate(IUserRepository users, IUserLockoutStore lockout, IPasswordHasher hasher, ISecretGenerator secrets,
    IReauthenticationProofRepository proofs, CheckInteractiveSession interactive, IIdentitySettings settings, IAuditLog audit, TimeProvider clock)
{
    public Task<ReauthenticationResult> ExecuteAsync(CurrentPrincipal principal, string? password, string? purpose, Guid? targetId,
        string? sourceAddress, CancellationToken ct)
    {
        _ = (users, lockout, hasher, secrets, proofs, interactive, settings, audit, clock);
        return Task.FromResult(new ReauthenticationResult("not_implemented"));
    }
}
