namespace DeviceCloud.Identity.Contracts;

/// <summary>
/// Stable error codes of the Identity module (docs/modules/identity.md section 5), the catalog that the adapters and the other
/// modules see. The domain raises a subset of them through <c>DomainErrorCodes</c>; a unit test keeps both in step.
/// </summary>
public static class IdentityErrorCodes
{
    public const string InvalidUserName = "invalid_username";
    public const string InvalidDisplayName = "invalid_display_name";
    public const string RoleNotAssignable = "role_not_assignable";
    public const string UserNotManageable = "user_not_manageable";

    /// <summary>An AI asked to manage users and its owner is neither admin nor superadmin (issue 0289).</summary>
    public const string UserManagementNotAllowed = "user_management_not_allowed";
    public const string InvalidRole = "invalid_role";
    public const string InsufficientRole = "insufficient_role";
    public const string UserNotFound = "user_not_found";
    public const string UserNotPending = "user_not_pending";
    public const string UserNotActive = "user_not_active";
    public const string UserNotDeactivated = "user_not_deactivated";
    public const string LastSuperadmin = "last_superadmin";
    public const string CannotChangeOwnRole = "cannot_change_own_role";
    public const string CannotDeactivateSelf = "cannot_deactivate_self";
    public const string InvitationInvalid = "invitation_invalid";
    public const string InvalidGrant = "invalid_grant";
    public const string InvalidDeviceName = "invalid_device_name";
    public const string DeviceNotFound = "device_not_found";
    public const string DeviceNotActive = "device_not_active";
    public const string DeviceAlreadyRevoked = "device_already_revoked";
    public const string DeviceNotRelinkRequired = "device_not_relink_required";
    public const string ForbiddenScopeAction = "forbidden_scope_action";
    /// <summary>An AI asked for a Token with actions its own credential does not have (mcp.md 4.5).</summary>
    public const string ScopeExceedsRequester = "scope_exceeds_requester";
    /// <summary>An AI asked for a Token that would outlive its own credential (mcp.md 4.5).</summary>
    public const string ExpirationExceedsRequester = "expiration_exceeds_requester";
    public const string InvalidScope = "invalid_scope";
    public const string GrantScopeRequired = "grant_scope_required";
    public const string NodeActionDenied = "node_action_denied";
    public const string ExpirationRequired = "expiration_required";
    public const string ExpirationTooLong = "expiration_too_long";
    public const string InvalidTokenName = "invalid_token_name";
    public const string InvalidTokenKind = "invalid_token_kind";
    public const string InvalidToken = "invalid_token";

    /// <summary>A valid <c>dc_ai_</c> Token on a surface that only takes API keys: everything outside <c>/mcp</c> (identity.md 15.3, U1).</summary>
    public const string TokenKindNotAllowed = "token_kind_not_allowed";
    public const string TokenNotFound = "token_not_found";
    public const string TokenAlreadyRevoked = "token_already_revoked";
    public const string InvalidRedirectUri = "invalid_redirect_uri";
    public const string ClientNotFound = "client_not_found";
    public const string ClientIsFirstParty = "client_is_first_party";
    public const string ClientTypeImmutable = "client_type_immutable";
    public const string ClientNotConfidential = "client_not_confidential";
    public const string ClientDisabled = "client_disabled";

    /// <summary><c>reason</c> of <see cref="InvalidRedirectUri"/>: a confidential client only takes https redirect URIs.</summary>
    public const string LoopbackNotAllowedForConfidential = "loopback_not_allowed_for_confidential";
    public const string ConsentRequestInvalid = "consent_request_invalid";
    public const string NodeNotFound = "node_not_found";
    public const string GrantVersionMismatch = "grant_version_mismatch";
    public const string GrantVersionRequired = "grant_version_required";
    public const string GrantNotFound = "grant_not_found";
    public const string UsernameTaken = "username_taken";
    public const string SetupAlreadyCompleted = "setup_already_completed";
    public const string InstallationCodeInvalid = "installation_code_invalid";
    public const string PasswordPolicyViolation = "password_policy_violation";
    public const string InvalidCredentials = "invalid_credentials";
    public const string InteractiveSessionRequired = "interactive_session_required";

    /// <summary>Q160: an OAuth client with "require out-of-band approval" cannot destroy over REST.</summary>
    public const string OutOfBandApprovalRequired = "out_of_band_approval_required";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
    public const string SessionNotFound = "session_not_found";
    public const string NoticeNotFound = "notice_not_found";
    public const string InvalidStatus = "invalid_status";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string InvalidCurrentPassword = "invalid_current_password";

    /// <summary>403 with <c>retryAfterSeconds</c>: reauthentication refused while the account is locked (identity.md 15.10).</summary>
    public const string AccountLocked = "account_locked";

    /// <summary>The common code for a reauthentication that does not name the object.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>A reauthentication purpose that does not exist (identity.md 17).</summary>
    public const string InvalidPurpose = "invalid_purpose";
    public const string SessionRevocationFailed = "session_revocation_failed";
    public const string UserNotSuperadmin = "user_not_superadmin";
    public const string PublicUrlNotConfigured = "public_url_not_configured";
    public const string DeviceSessionRequired = "device_session_required";
}
