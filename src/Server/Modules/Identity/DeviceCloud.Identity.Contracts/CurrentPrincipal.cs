namespace DeviceCloud.Identity.Contracts;

/// <summary>Who is calling (identity.md 3.4): a User with an interactive or OAuth Session, a Device, or an opaque Token.</summary>
public enum PrincipalType { User = 0, Device = 1, Token = 2 }

/// <summary>Kind of Session, from the <c>dc_kind</c> claim (<c>pwa</c>, <c>device</c>, <c>oauth_client</c>).</summary>
public enum SessionKind { Pwa = 0, Device = 1, OAuthClient = 2 }

/// <summary>Global role of the owning user. Same values as the domain enum, which Contracts cannot reference.</summary>
public enum GlobalRole { User = 0, Admin = 1, Superadmin = 2 }

/// <summary>Kind of an opaque Token: <c>api_key</c> (REST) or <c>ai</c> (MCP).</summary>
public enum TokenCredentialKind { ApiKey = 0, Ai = 1 }

/// <summary>Scope of an opaque Token or of the grant of an OAuth client: the Nodes it reaches and the actions it allows.</summary>
public sealed record TokenScope(IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions);

/// <summary>The authenticated principal of a request, built by the inbound adapters from the claims.</summary>
public sealed record CurrentPrincipal(
    PrincipalType Type,
    Guid PrincipalId,        // UserId, DeviceId or TokenId
    Guid UserId,             // owning user (the same when Type = User)
    GlobalRole Role,         // global role of the owning user
    TokenScope? Scope,       // Type = Token and SessionKind = OAuthClient; an OAuthClient without it may reach nothing
    Guid? SessionId,
    SessionKind? SessionKind) // null when Type = Token
{
    /// <summary>The OAuth client of an <c>OAuthClient</c> Session or of a client grant.</summary>
    public string? ClientId { get; init; }

    /// <summary>The client grant behind an <c>OAuthClient</c> principal.</summary>
    public Guid? GrantId { get; init; }

    /// <summary>"Require out of band approval" of the Token or of the client grant (identity.md 15.4).</summary>
    public bool RequireOutOfBandApproval { get; init; }

    /// <summary>Expiry of the Token; null for a client grant and for interactive principals.</summary>
    public DateTimeOffset? CredentialExpiresAt { get; init; }

    /// <summary>Only Type = Token: tells an <c>ai</c> Token from an <c>api_key</c>.</summary>
    public TokenCredentialKind? TokenKind { get; init; }
}

/// <summary>Names of the claims of the access tokens (identity.md 6.1). Shared by the issuer and the inbound adapters.</summary>
public static class IdentityClaims
{
    public const string ClientId = "dc_client";
    public const string GrantId = "dc_grant";
    public const string RequireOutOfBandApproval = "dc_oob";
    public const string CredentialExpiresAt = "dc_credential_expires";
    public const string TokenKind = "dc_token_kind";
    public const string Subject = "sub";
    public const string Role = "dc_role";
    public const string Kind = "dc_kind";
    public const string Device = "dc_device";
    public const string Session = "dc_session";
    public const string SecurityStamp = "dc_stamp";

    /// <summary>Only in the login cookie: the version of the password that was verified.</summary>
    public const string CredentialVersion = "dc_credential";

    /// <summary>Claims of an opaque Token (issue 0030). They never travel in a bearer: the Token handler builds them from the stored Token.</summary>
    public const string Token = "dc_token";
    public const string ScopeNode = "dc_scope_node";
    public const string ScopeAction = "dc_scope_action";

    public const string KindPwa = "pwa";
    public const string KindDevice = "device";
    public const string KindOAuthClient = "oauth_client";
    public const string KindToken = "token";
}

/// <summary>
/// For work that may outlive its request, in a service scope of its own (a tool of /mcp): fixes who the
/// <see cref="ICurrentPrincipalAccessor"/> of that scope answers, because later there is no request to read it from.
/// </summary>
public interface ICurrentPrincipalPin
{
    void Pin(CurrentPrincipal principal);
}
