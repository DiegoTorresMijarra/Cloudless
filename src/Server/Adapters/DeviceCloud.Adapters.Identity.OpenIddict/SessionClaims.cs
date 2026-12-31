using DeviceCloud.Identity.Application.Clients;
using System.Security.Claims;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using OpenIddict.Abstractions;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>Reads and writes the <c>dc_*</c> claims of a Session (identity.md 6.1). The only place that knows their wire form.</summary>
internal static class SessionClaims
{
    /// <summary>Name of the authorization property that stores the <see cref="SessionKind"/> of the Session.</summary>
    public const string KindProperty = "dc_kind";

    /// <summary>Name of the authorization property that stores the Device of a Device Session.</summary>
    public const string DeviceProperty = "dc_device";

    public const string GrantProperty = "dc_grant";

    public static string KindName(SessionKind kind) => kind switch
    {
        SessionKind.Pwa => IdentityClaims.KindPwa,
        SessionKind.Device => IdentityClaims.KindDevice,
        _ => IdentityClaims.KindOAuthClient,
    };

    public static SessionKind? ParseKind(string? name) => name switch
    {
        IdentityClaims.KindPwa => SessionKind.Pwa,
        IdentityClaims.KindDevice => SessionKind.Device,
        IdentityClaims.KindOAuthClient => SessionKind.OAuthClient,
        _ => null,
    };

    /// <summary>
    /// The subject of a Session from a principal that carries the claims of this server (a code, a refresh token or an access
    /// token), with its Session when it has one (the login cookie has none). <c>false</c> when something is missing; a Device is
    /// read too, but nothing here validates it. With <paramref name="stampOptionalForDevice"/> a Device Session without
    /// <c>dc_stamp</c> is read as well (its credential does not depend on the stamp, Q34; it depends on its current Session).
    /// </summary>
    public static bool TryReadSubject(ClaimsPrincipal principal, string? clientId, out SessionSubject subject, bool stampOptionalForDevice = false)
    {
        subject = null!;
        if (!Guid.TryParse(principal.FindFirst(IdentityClaims.Subject)?.Value, out var userId)
            || ParseKind(principal.FindFirst(IdentityClaims.Kind)?.Value) is not { } kind
            || string.IsNullOrEmpty(clientId))
            return false;
        var stamp = principal.FindFirst(IdentityClaims.SecurityStamp)?.Value;
        if (string.IsNullOrEmpty(stamp))
        {
            if (!(stampOptionalForDevice && kind == SessionKind.Device))
                return false;
            stamp = "";
        }

        // The role carried by a code, a token or the cookie is informative: ValidateSession returns the current one.
        _ = Enum.TryParse<GlobalRole>(principal.FindFirst(IdentityClaims.Role)?.Value, ignoreCase: true, out var role);
        DeviceId? device = Guid.TryParse(principal.FindFirst(IdentityClaims.Device)?.Value, out var deviceId) ? new DeviceId(deviceId) : null;
        subject = new SessionSubject(new UserId(userId), role, kind, device, new ClientId(clientId), stamp, SessionOf(principal))
        {
            GrantId = Guid.TryParse(principal.FindFirst(IdentityClaims.GrantId)?.Value, out var grant) ? grant : null,
        };
        return true;
    }

    /// <summary>The Session of a principal: its authorization id, or the <c>dc_session</c> claim.</summary>
    public static SessionId? SessionOf(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.GetAuthorizationId() ?? principal.FindFirst(IdentityClaims.Session)?.Value, out var id) ? new SessionId(id) : null;

    public static bool IsForMcp(ClaimsPrincipal principal) =>
        principal.HasScope(McpResources.Scope) || principal.GetAudiences().Any();

    /// <summary>The claims of a new token of the Session. Only <c>dc_stamp</c> and the claims for the access token are listed here.</summary>
    public static ClaimsPrincipal BuildPrincipal(SessionSubject subject, string sessionId, IEnumerable<string> scopes)
    {
        var identity = new ClaimsIdentity("DeviceCloud", OpenIddictConstants.Claims.Name, OpenIddictConstants.Claims.Role);
        identity.AddClaim(new Claim(OpenIddictConstants.Claims.Subject, subject.UserId.Value.ToString())
            .SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken));
        identity.AddClaim(new Claim(IdentityClaims.Role, subject.Role.ToString().ToLowerInvariant()).SetDestinations(OpenIddictConstants.Destinations.AccessToken));
        identity.AddClaim(new Claim(IdentityClaims.Kind, KindName(subject.Kind)).SetDestinations(OpenIddictConstants.Destinations.AccessToken));
        identity.AddClaim(new Claim(IdentityClaims.Session, sessionId).SetDestinations(OpenIddictConstants.Destinations.AccessToken));
        // The stamp travels in the access token (encrypted) so that every request can be validated against the user (issue 0024).
        identity.AddClaim(new Claim(IdentityClaims.SecurityStamp, subject.SecurityStamp).SetDestinations(OpenIddictConstants.Destinations.AccessToken));
        if (subject.DeviceId is { } device)
            identity.AddClaim(new Claim(IdentityClaims.Device, device.Value.ToString()).SetDestinations(OpenIddictConstants.Destinations.AccessToken));

        if (subject.GrantId is { } grantId)
            identity.AddClaim(new Claim(IdentityClaims.GrantId, grantId.ToString()).SetDestinations(OpenIddictConstants.Destinations.AccessToken));

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopes);
        return principal;
    }
}
