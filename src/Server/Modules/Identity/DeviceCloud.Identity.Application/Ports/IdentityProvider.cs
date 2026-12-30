using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Ports;

public enum SessionStatus { Active = 0, Revoked = 1 }

/// <summary>A Session as the domain sees it (identity.md 2.2). The adapter owns its storage.</summary>
public sealed record SessionInfo(SessionId Id, SessionKind Kind, UserId UserId, DeviceId? DeviceId, ClientId ClientId,
    DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, SessionStatus Status, string? UserAgent)
{
    /// <summary>The client grant the Session was opened under; null for first-party Sessions.</summary>
    public Guid? GrantId { get; init; }

    /// <summary>Scopes granted to the Session.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

/// <summary>Filter of Sessions; every property that is set narrows the result. <see cref="ExceptSessionId"/> keeps one out.</summary>
public sealed record SessionQuery
{
    public UserId? UserId { get; init; }
    public IReadOnlyCollection<SessionKind>? Kinds { get; init; }
    public DeviceId? DeviceId { get; init; }
    public ClientId? ClientId { get; init; }
    public SessionId? ExceptSessionId { get; init; }

    /// <summary>Only that Session (issue 0141: a content ticket asks on every use whether its Session is still active).</summary>
    public SessionId? SessionId { get; init; }
    public SessionStatus? Status { get; init; }

    /// <summary>
    /// Only the Sessions that issued an access or a refresh token. An authorization whose code was never redeemed (the PWA went away
    /// after <c>/connect/authorize</c>) is not a Session the user can use, so their own list leaves it out (final review of E1).
    /// </summary>
    public bool WithTokensOnly { get; init; }
}

/// <summary>
/// What a Session is about, used to issue and to validate tokens (identity.md 3.2). <paramref name="Session"/> is the Session the
/// token belongs to, when there is one (a refresh token or an access token); it is <c>null</c> in a login or a link grant, where the
/// Session does not exist yet. <c>ValidateSession</c> needs it for a Device Session (<c>SessionId == Device.CredentialId</c>, issue 0034).
/// </summary>
public sealed record SessionSubject(UserId UserId, GlobalRole Role, SessionKind Kind, DeviceId? DeviceId, ClientId ClientId,
    string SecurityStamp, SessionId? Session = null)
{
    /// <summary>
    /// Version of the password that was verified, only for the subject of a login cookie: a later change of the password (not a
    /// rehash of the same one) leaves the cookie worthless, although an own change keeps the Security Stamp. <c>null</c> for tokens.
    /// </summary>
    public string? CredentialVersion { get; init; }

    /// <summary>The grant a third-party client Session was issued under (claim <c>dc_grant</c>).</summary>
    public Guid? GrantId { get; init; }

    /// <summary>What that grant allows now; set by the validation of the Session.</summary>
    public SessionGrant? Grant { get; init; }
}

/// <summary>The grant a user has in force for a client.</summary>
public sealed record LiveGrant(ClientGrantId Id, IReadOnlyList<string> GrantedScopes);

/// <summary>The live scope of a client grant, as read for one request.</summary>
public sealed record SessionGrant(ClientGrantId Id, Domain.TokenScope Scope, bool RequireOutOfBandApproval);

/// <summary>Why a grant or a Session validation was refused. The wire never tells which one (anti-enumeration).</summary>
public enum GrantDenialReason
{
    InvalidCredentials = 0,
    UserLocked,
    UserNotActive,
    InvalidGrant,
    SessionNotCurrent,
    SecurityStampChanged,
    DeviceNotActive,

    /// <summary>A third-party client Session without a live grant of its user and client.</summary>
    ClientGrantMissing,

    /// <summary>The request itself is malformed (<c>invalid_request</c>); nothing was consumed.</summary>
    InvalidRequest,
}

/// <summary>Outcome of a grant: <see cref="Granted"/> with the subject, or <see cref="Denied"/> with the reason.</summary>
public abstract record GrantDecision
{
    private GrantDecision() { }

    /// <param name="Relinked">The grant relinked an existing Device (Q34): the Session is a new credential of the same Device.</param>
    /// <param name="Owner">The account the Device now belongs to; only the link and the relink carry it (identity.md 14.3).</param>
    public sealed record Granted(SessionSubject Subject, bool Relinked = false, DeviceOwner? Owner = null) : GrantDecision;

    public sealed record Denied(GrantDenialReason Reason) : GrantDecision;
}

/// <summary>The names of the account a linked Device belongs to.</summary>
public sealed record DeviceOwner(string UserName, string DisplayName);

/// <summary>Credentials of an interactive login (issue 0023 completes the use case).</summary>
public sealed record PasswordLogin(string UserName, string Password, ClientId ClientId, string? SourceAddress);

/// <summary>Redemption of a Device link code (issue 0028 completes the use case).</summary>
public sealed record DeviceLinkRedemption(string? Code, string? DeviceName, string? Platform, ClientId ClientId, string? SourceAddress);

/// <summary>An OAuth client as the authorization server reports it.</summary>
public sealed record OAuthClientDescriptor(ClientId ClientId, string DisplayName, OAuthClientKind Kind,
    IReadOnlyList<string> RedirectUris, IReadOnlyList<string> AllowedScopes, bool RequireConsent, DateTimeOffset CreatedAt,
    DateTimeOffset? DisabledAt)
{
    /// <summary>The disabling of the client is already in the audit log; until then a retry has to record it.</summary>
    public bool DisableAudited { get; init; }

    /// <summary>Who registered a third-party client; null for first-party clients and for those registered before it was stored.</summary>
    public Guid? CreatedByUserId { get; init; }

    /// <summary>The client authenticates with a secret (Q118).</summary>
    public bool Confidential { get; init; }

    /// <summary>When the current secret was issued; null for public clients.</summary>
    public DateTimeOffset? SecretRotatedAt { get; init; }
}

public sealed record OAuthClientRegistration(string DisplayName, IReadOnlyList<string> RedirectUris, IReadOnlyList<string> AllowedScopes,
    bool RequireConsent, Guid? CreatedByUserId = null)
{
    /// <summary>Present for a confidential client. The authorization server only keeps its hash.</summary>
    public string? ClientSecret { get; init; }

    public override string ToString() => $"{nameof(OAuthClientRegistration)} {{ DisplayName = {DisplayName} }}"; // never the secret
}

public sealed record OAuthClientUpdate(string? DisplayName, IReadOnlyList<string>? RedirectUris, IReadOnlyList<string>? AllowedScopes);

/// <summary>Output port: the application manages Sessions and clients on the authorization server (identity.md 3.2).</summary>
public interface IIdentityProvider
{
    Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct);

    Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct);

    /// <summary>Revokes every Session that matches the filter, except <see cref="SessionQuery.ExceptSessionId"/>. Returns how many.</summary>
    Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct);

    Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct);

    Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct);

    /// <summary>Disables the client and revokes its Sessions.</summary>
    Task DisableClientAsync(ClientId clientId, CancellationToken ct);

    /// <summary>
    /// Replaces the secret of a confidential client and revokes its active Sessions, all or nothing; its grants stay.
    /// Throws <see cref="IdentityConcurrencyException"/> if the client was changed or disabled meanwhile.
    /// </summary>
    Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct);

    /// <summary>Remembers that the disabling of the client has been audited (<see cref="OAuthClientDescriptor.DisableAudited"/>).</summary>
    Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct);

    Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct);
}

/// <summary>Input facade: the adapter asks the application for decisions during the OAuth flows (use cases of 0023, 0024 and 0028).</summary>
public interface IIdentityGrantService
{
    Task<LiveGrant?> FindLiveGrantAsync(UserId user, ClientId client, CancellationToken ct);

    Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct);

    Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct);

    /// <summary>
    /// The adapter created the Session of a Device just linked by <see cref="RedeemDeviceLinkCodeAsync"/>: its id becomes the credential of
    /// the Device. Returns false (and the adapter revokes the Session) if the Device already had one or was revoked.
    /// </summary>
    Task<bool> OnDeviceSessionIssuedAsync(DeviceId device, SessionId session, bool relinked, string? sourceAddress, CancellationToken ct);

    /// <summary>A refresh token of a Device Session was redeemed: <c>Device.LastSeenAt</c> is refreshed, at most once per minute.</summary>
    Task OnSessionRefreshedAsync(SessionSubject subject, CancellationToken ct);

    /// <summary>On refresh and on every access token. Returns the subject with the CURRENT role read from the database.</summary>
    Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct);

    /// <summary>
    /// A refresh token that was already redeemed came back (outside the grace window of its Session type): the whole family is
    /// revoked, access tokens included, and <c>identity.session.reuse_detected</c> is audited.
    /// </summary>
    Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct);

    /// <summary>
    /// <see cref="ValidateSessionAsync"/> refused a Session (on refresh or on an access token): it is revoked and
    /// <c>identity.session.revoked</c> is audited with the reason.
    /// </summary>
    Task OnSessionInvalidatedAsync(SessionId session, SessionSubject subject, GrantDenialReason reason, CancellationToken ct);

    /// <summary>
    /// A client revoked a token at <c>/connect/revoke</c>: the whole Session is revoked (the revocation of a token is the end of
    /// its Session, ADR-0008) and <c>identity.session.revoked</c> is audited with the reason <c>token_revoked</c>.
    /// </summary>
    Task OnTokenRevokedAsync(SessionId session, UserId user, CancellationToken ct);
}

/// <summary>When the new secret was stored and the Sessions revoked with it.</summary>
public sealed record ClientSecretRotation(DateTimeOffset RotatedAt, IReadOnlyList<SessionInfo> RevokedSessions);
