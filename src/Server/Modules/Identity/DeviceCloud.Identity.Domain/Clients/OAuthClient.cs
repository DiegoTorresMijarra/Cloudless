using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// Descriptor of an OAuth client. Not persisted by Identity: the authorization server (behind
/// <c>IIdentityProvider</c>) is the source of truth; this type only validates registrations.
/// </summary>
public sealed record OAuthClient
{
    /// <summary>Scopes a registered client may be allowed. <c>dc.api</c> and <c>dc.mcp</c> exclude each other (identity.md 15.3).</summary>
    public static readonly IReadOnlyList<string> KnownScopes = ["openid", "profile", "offline_access", "dc.api", "dc.mcp"];

    public string ClientId { get; }
    public string DisplayName { get; }
    public OAuthClientKind Kind { get; }
    public IReadOnlyList<Uri> RedirectUris { get; }
    public IReadOnlyList<string> AllowedScopes { get; }
    public bool RequireConsent { get; }
    public DateTimeOffset CreatedAt { get; }
    public UserId? CreatedByUserId { get; }
    public DateTimeOffset? DisabledAt { get; init; }

    private OAuthClient(string clientId, string displayName, OAuthClientKind kind, IReadOnlyList<Uri> redirectUris,
        IReadOnlyList<string> allowedScopes, bool requireConsent, DateTimeOffset createdAt, UserId? createdBy,
        DateTimeOffset? disabledAt)
    {
        ClientId = clientId;
        DisplayName = displayName;
        Kind = kind;
        RedirectUris = redirectUris;
        AllowedScopes = allowedScopes;
        RequireConsent = requireConsent;
        CreatedAt = createdAt;
        CreatedByUserId = createdBy;
        DisabledAt = disabledAt;
    }

    /// <summary>Validates redirect URIs and scopes. Third-party clients always require consent.</summary>
    public static OAuthClient Register(string clientId, string displayName, OAuthClientKind kind,
        IEnumerable<string> redirectUris, IEnumerable<string> allowedScopes, bool requireConsent,
        DateTimeOffset now, UserId? createdBy)
    {
        if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("A client id is required.", nameof(clientId));
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("A display name is required.", nameof(displayName));

        var uris = redirectUris.Select(ParseRedirectUri).DistinctBy(u => u.AbsoluteUri).ToArray();
        if (uris.Length == 0) throw new IdentityDomainException(DomainErrorCodes.InvalidRedirectUri);

        var scopes = allowedScopes.Distinct(StringComparer.Ordinal).ToArray();
        if (scopes.Length == 0 || scopes.Any(s => !KnownScopes.Contains(s))
            || (scopes.Contains("dc.api") && scopes.Contains("dc.mcp")))
            throw new IdentityDomainException(DomainErrorCodes.InvalidScope);

        return new OAuthClient(clientId, displayName.Trim(), kind, uris, scopes,
            requireConsent || kind == OAuthClientKind.ThirdParty, now, createdBy, null);
    }

    public bool IsFirstParty => Kind != OAuthClientKind.ThirdParty;

    public bool IsDisabled => DisabledAt is not null;

    public OAuthClient Disable(DateTimeOffset now) => this with { DisabledAt = DisabledAt ?? now };

    /// <summary>Exact match, as OAuth requires: no wildcards and no prefix matching.</summary>
    public bool AllowsRedirectUri(string? candidate) =>
        candidate is not null && RedirectUris.Any(u => string.Equals(u.OriginalString, candidate, StringComparison.Ordinal));

    /// <summary>Redirect URIs must be absolute, without fragment, over HTTPS, or HTTP on loopback (127.0.0.1 or localhost).</summary>
    private static Uri ParseRedirectUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.Fragment) || value.Contains('#') || value.Contains('*')
            || !string.IsNullOrEmpty(uri.UserInfo))
            throw new IdentityDomainException(DomainErrorCodes.InvalidRedirectUri);

        var isHttps = uri.Scheme == Uri.UriSchemeHttps;
        var isLoopbackHttp = uri.Scheme == Uri.UriSchemeHttp && (uri.Host is "127.0.0.1" or "localhost");
        if (!isHttps && !isLoopbackHttp) throw new IdentityDomainException(DomainErrorCodes.InvalidRedirectUri);
        return uri;
    }
}
