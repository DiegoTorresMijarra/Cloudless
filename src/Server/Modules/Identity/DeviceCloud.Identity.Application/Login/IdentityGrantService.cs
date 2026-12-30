using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Devices;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>Facade the OpenIddict adapter calls during the flows.</summary>
public sealed class IdentityGrantService(AuthenticatePassword authenticate, ValidateSession validate, RedeemDeviceLinkCode redeem,
    CompleteDeviceLink completeLink, IDeviceRepository devices, IIdentityProvider provider,
    IAuditLog audit, TimeProvider clock, IClientGrantRepository grants) : IIdentityGrantService
{
    public async Task<LiveGrant?> FindLiveGrantAsync(UserId user, ClientId client, CancellationToken ct) =>
        await grants.GetActiveAsync(user, client.Value, ct) is { } grant ? new LiveGrant(grant.Id, grant.GrantedScopes) : null;


    public Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct) => authenticate.ExecuteAsync(login, ct);

    public Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct) => validate.ExecuteAsync(subject, ct);

    public Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct) => redeem.ExecuteAsync(redemption, ct);

    public Task<bool> OnDeviceSessionIssuedAsync(DeviceId device, SessionId session, bool relinked, string? sourceAddress, CancellationToken ct) =>
        relinked ? completeLink.RelinkAsync(device, session, sourceAddress, ct) : completeLink.ExecuteAsync(device, session, sourceAddress, ct);

    public async Task OnSessionRefreshedAsync(SessionSubject subject, CancellationToken ct)
    {
        if (subject is { Kind: SessionKind.Device, DeviceId: { } device })
            await devices.TryTouchLastSeenAsync(device, clock.GetUtcNow(), ct);
    }

    /// <summary>
    /// Revokes the whole family (the Session: its refresh and access tokens) and audits <c>identity.session.reuse_detected</c>.
    /// For a <c>Device</c> Session the Device moves to <c>RelinkRequired</c> (Q34), but only if that Session is still its credential: a
    /// token of an old family never touches a Device that was relinked since (Q64). The adapter decides what is reuse (the grace of
    /// <c>DeviceRefreshReuseLeeway</c> and the serialization per family, issue 0034) and has already revoked the Session; revoking it
    /// here again is a no-op that keeps the family closed even if an adapter did not.
    /// </summary>
    public async Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct)
    {
        await provider.RevokeSessionAsync(session, ct);
        if (subject is { Kind: SessionKind.Device, DeviceId: { } device })
            await devices.TryClearCredentialAsync(device, session, ct);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.System, IdentityAuditActions.SessionReuseDetected,
            AuditOutcome.Succeeded, null, session.Value, Details(subject, null), null), ct);
    }

    public async Task OnSessionInvalidatedAsync(SessionId session, SessionSubject subject, GrantDenialReason reason, CancellationToken ct)
    {
        await provider.RevokeSessionAsync(session, ct);
        await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.System, session, subject.Kind, Snake(reason), null, ct);
    }

    public async Task OnTokenRevokedAsync(SessionId session, UserId user, CancellationToken ct)
    {
        if (await provider.RevokeSessionAsync(session, ct))
            await SessionAudit.RevokedAsync(audit, clock, AuditPrincipal.User(user.Value), session, null, "token_revoked", null, ct);
    }

    private static Dictionary<string, string> Details(SessionSubject subject, string? reason)
    {
        var details = new Dictionary<string, string> { ["userId"] = subject.UserId.Value.ToString(), ["kind"] = SessionKinds.Name(subject.Kind) };
        if (reason is not null) details["reason"] = reason;
        return details;
    }

    private static string Snake(GrantDenialReason reason) => reason switch
    {
        GrantDenialReason.SecurityStampChanged => "security_stamp_changed",
        GrantDenialReason.UserNotActive => "user_not_active",
        GrantDenialReason.DeviceNotActive => "device_not_active",
        GrantDenialReason.SessionNotCurrent => "session_not_current",
        GrantDenialReason.UserLocked => "user_locked",
        GrantDenialReason.InvalidCredentials => "invalid_credentials",
        GrantDenialReason.ClientGrantMissing => "client_grant_missing",
        _ => "invalid_grant",
    };
}
