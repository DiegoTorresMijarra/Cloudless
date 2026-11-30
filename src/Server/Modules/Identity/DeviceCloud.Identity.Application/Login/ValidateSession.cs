using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// Validates a Session against the user: it exists, is active and (except for a Device) the Security Stamp did not change. Returns the subject with the
/// CURRENT role. A lockout does not close Sessions (identity.md 6.5). A <c>Device</c> Session also needs its Device to exist, belong to
/// the user and not be revoked; whether the Session is still the credential of the Device (<c>CredentialId</c>) is issue 0034.
/// </summary>
public sealed class ValidateSession(IUserRepository users, IDeviceRepository devices)
{
    public async Task<GrantDecision> ExecuteAsync(SessionSubject subject, CancellationToken ct)
    {
        if (subject.Kind is not (SessionKind.Pwa or SessionKind.OAuthClient or SessionKind.Device))
            return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);

        var user = await users.GetAsync(subject.UserId, ct);
        if (user is null)
            return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);
        if (user.Status != UserStatus.Active)
            return new GrantDecision.Denied(GrantDenialReason.UserNotActive);
        // The credential of a Device does not depend on the SecurityStamp of its user (Q34): a password change must not unlink the agents.
        if (subject.Kind != SessionKind.Device && !string.Equals(user.SecurityStamp, subject.SecurityStamp, StringComparison.Ordinal))
            return new GrantDecision.Denied(GrantDenialReason.SecurityStampChanged);

        if (subject.Kind == SessionKind.Device)
        {
            var device = subject.DeviceId is { } id ? await devices.GetAsync(id, ct) : null;
            if (device is null || device.UserId != user.Id)
                return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);
            if (device.RevokedAt is not null)
                return new GrantDecision.Denied(GrantDenialReason.DeviceNotActive);
        }

        return new GrantDecision.Granted(subject with { Role = user.Role });
    }
}
