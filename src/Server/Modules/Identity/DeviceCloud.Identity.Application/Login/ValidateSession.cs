using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// Validates a Pwa or OAuthClient Session against the user: it exists, is active and the Security Stamp did not change.
/// Returns the subject with the CURRENT role. A lockout does not close Sessions (identity.md 6.5). Device Sessions are issue 0028.
/// </summary>
public sealed class ValidateSession(IUserRepository users)
{
    public async Task<GrantDecision> ExecuteAsync(SessionSubject subject, CancellationToken ct)
    {
        if (subject.Kind is not (SessionKind.Pwa or SessionKind.OAuthClient))
            return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);

        var user = await users.GetAsync(subject.UserId, ct);
        if (user is null)
            return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);
        if (user.Status != UserStatus.Active)
            return new GrantDecision.Denied(GrantDenialReason.UserNotActive);
        if (!string.Equals(user.SecurityStamp, subject.SecurityStamp, StringComparison.Ordinal))
            return new GrantDecision.Denied(GrantDenialReason.SecurityStampChanged);

        return new GrantDecision.Granted(subject with { Role = user.Role });
    }
}
