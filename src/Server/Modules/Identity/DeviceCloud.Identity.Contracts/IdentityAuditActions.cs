namespace DeviceCloud.Identity.Contracts;

/// <summary>Audit actions of the Identity module (docs/modules/identity.md 7.2 and 13.2). Use these constants, never literals.</summary>
public static class IdentityAuditActions
{
    public const string SetupCompleted = "identity.setup.completed";
    public const string LoginSucceeded = "identity.login.succeeded";
    public const string LoginFailed = "identity.login.failed";
    public const string UserLocked = "identity.user.locked";
    public const string UserUnlocked = "identity.user.unlocked";
    public const string PasswordChanged = "identity.password.changed";
    public const string PasswordResetIssued = "identity.password.reset_issued";
    public const string UserCreated = "identity.user.created";
    public const string InvitationIssued = "identity.invitation.issued";
    public const string InvitationAccepted = "identity.invitation.accepted";
    public const string UserRoleChanged = "identity.user.role_changed";
    public const string UserDeactivated = "identity.user.deactivated";
    public const string UserReactivated = "identity.user.reactivated";
    public const string DeviceLinkCodeIssued = "identity.device.link_code_issued";
    public const string DeviceLinked = "identity.device.linked";
    public const string DeviceRelinked = "identity.device.relinked";
    public const string DeviceRevoked = "identity.device.revoked";
    public const string DeviceRelinkForced = "identity.device.relink_forced";
    public const string SessionRevoked = "identity.session.revoked";
    public const string ClientGrantRevoked = "identity.client_grant.revoked";
    public const string ClientGrantCreated = "identity.client_grant.created";
    public const string ClientGrantUpdated = "identity.client_grant.updated";
    public const string ConsentDenied = "identity.consent.denied";
    public const string TokenUpdated = "identity.token.updated";
    public const string SessionReuseDetected = "identity.session.reuse_detected";
    public const string SessionRevocationFailed = "identity.session.revocation_failed";
    public const string TokenIssued = "identity.token.issued";
    public const string TokenRevoked = "identity.token.revoked";
    public const string OAuthClientRegistered = "identity.oauth_client.registered";
    public const string OAuthClientUpdated = "identity.oauth_client.updated";
    public const string OAuthClientDisabled = "identity.oauth_client.disabled";
    public const string OAuthClientSecretRotated = "identity.oauth_client.secret_rotated";
    public const string OAuthClientAuthenticationFailed = "identity.oauth_client.authentication_failed";
    public const string AccessDenied = "identity.access.denied";
    public const string RecoveryUsed = "identity.recovery.used";
    public const string SecurityNoticeAcknowledged = "identity.security_notice.acknowledged";
    public const string DeviceUnlinked = "identity.device.unlinked";
    public const string ReauthenticationSucceeded = "identity.reauthentication.succeeded";
    public const string ReauthenticationFailed = "identity.reauthentication.failed";
    public const string ReauthenticationProofRejected = "identity.reauthentication.proof_rejected";
}
