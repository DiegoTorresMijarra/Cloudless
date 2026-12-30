namespace DeviceCloud.Identity.Contracts;

/// <summary>Who is calling (identity.md 3.4): a User with an interactive or OAuth Session, a Device, or an opaque Token.</summary>
public enum PrincipalType { User = 0, Device = 1, Token = 2 }

/// <summary>Kind of Session, from the <c>dc_kind</c> claim (<c>pwa</c>, <c>device</c>, <c>oauth_client</c>).</summary>
public enum SessionKind { Pwa = 0, Device = 1, OAuthClient = 2 }

/// <summary>Global role of the owning user. Same values as the domain enum, which Contracts cannot reference.</summary>
public enum GlobalRole { User = 0, Admin = 1, Superadmin = 2 }

/// <summary>Scope of an opaque Token: the Nodes it reaches and the actions it allows.</summary>
public sealed record TokenScope(IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions);

/// <summary>The authenticated principal of a request, built by the inbound adapters from the claims.</summary>
public sealed record CurrentPrincipal(
    PrincipalType Type,
    Guid PrincipalId,        // UserId, DeviceId or TokenId
    Guid UserId,             // owning user (the same when Type = User)
    GlobalRole Role,         // global role of the owning user
    TokenScope? Scope,       // only Type = Token
    Guid? SessionId,
    SessionKind? SessionKind); // null when Type = Token

/// <summary>Names of the claims of the access tokens (identity.md 6.1). Shared by the issuer and the inbound adapters.</summary>
public static class IdentityClaims
{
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
