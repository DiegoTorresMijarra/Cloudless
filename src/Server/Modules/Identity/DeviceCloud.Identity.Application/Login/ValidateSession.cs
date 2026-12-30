using System.Globalization;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>
/// Validates a Session against the user: it exists, is active and (except for a Device) the Security Stamp did not change. Returns the subject with the
/// CURRENT role. A lockout does not close Sessions (identity.md 6.5). A <c>Device</c> Session also needs its Device to exist, belong to
/// the user and not be revoked, and the Session must be the credential of the Device (<c>Device.CredentialId</c>, Q64, issue 0034):
/// a Session of an old family, or any Session of a Device in <c>RelinkRequired</c>, is <c>SessionNotCurrent</c>. This check covers the
/// refresh grant and every access token; the link and relink grants do not go through here.
/// </summary>
public sealed class ValidateSession(IUserRepository users, IDeviceRepository devices, IClientGrantRepository grants, TimeProvider clock)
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
        if (subject.CredentialVersion is { } version)
        {
            var credential = await users.GetPasswordCredentialAsync(user.Id, ct);
            if (credential is null || version != VersionOf(credential))
                return new GrantDecision.Denied(GrantDenialReason.SecurityStampChanged);
        }

        if (subject.Kind == SessionKind.Device)
        {
            var device = subject.DeviceId is { } id ? await devices.GetAsync(id, ct) : null;
            if (device is null || device.UserId != user.Id)
                return new GrantDecision.Denied(GrantDenialReason.InvalidGrant);
            if (device.RevokedAt is not null)
                return new GrantDecision.Denied(GrantDenialReason.DeviceNotActive);
            if (subject.Session is not { } session || device.CredentialId != session)
                return new GrantDecision.Denied(GrantDenialReason.SessionNotCurrent);
        }

        SessionGrant? granted = null;
        if (subject.Kind == SessionKind.OAuthClient)
        {
            // The grant is read on every request: revoking or narrowing it applies to the next one.
            var grant = subject.GrantId is { } grantId ? await grants.GetAsync(new ClientGrantId(grantId), ct) : null;
            if (grant is null || grant.IsRevoked || grant.UserId != user.Id || grant.ClientId != subject.ClientId.Value)
                return new GrantDecision.Denied(GrantDenialReason.ClientGrantMissing);
            var now = clock.GetUtcNow();
            if (grant.LastUsedAt is not { } last || now - last >= TimeSpan.FromMinutes(1))
                await grants.TouchLastUsedAsync(grant.Id, now, ct);
            granted = new SessionGrant(grant.Id, grant.Scope, grant.RequireOutOfBandApproval);
        }

        return new GrantDecision.Granted(subject with { Role = user.Role, Grant = granted });
    }

    /// <summary>Changes when the user sets a new password; a rehash of the same password keeps it.</summary>
    internal static string VersionOf(UserCredential credential) =>
        (credential.ChangedAt?.UtcTicks ?? 0).ToString(CultureInfo.InvariantCulture);
}
