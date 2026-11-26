using System.Security.Claims;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// Passthrough endpoints. The rules live in <c>IIdentityGrantService</c> and the use cases of the Identity module; this class only
/// translates between OpenIddict and them. Issue 0023: authorization code with PKCE and userinfo. Refresh (0024) and the Device
/// link code (0028) are not implemented yet.
/// </summary>
internal static class OidcEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/connect/authorize", ["GET", "POST"], Authorize);
        endpoints.MapPost("/connect/token", Token);
        endpoints.MapMethods("/connect/userinfo", ["GET", "POST"], UserInfo);
    }

    /// <summary>
    /// Without the login cookie the browser goes to the PWA login page carrying the original request; with it, a Pwa Session (an
    /// OpenIddict authorization entry) is created and the code is issued. The cookie is re-validated against the user every time.
    /// </summary>
    private static async Task<IResult> Authorize(HttpContext http, IIdentityGrantService grants,
        IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations, TimeProvider clock)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict server request is not available.");

        var subject = await ReadLoginCookieAsync(http, request, grants);
        if (subject is null)
        {
            if (request.HasPromptValue(PromptValues.None))
                return Error(Errors.LoginRequired, "The user is not signed in.");
            return LoginRedirect(http);
        }

        var application = await applications.FindByClientIdAsync(request.ClientId!)
            ?? throw new InvalidOperationException("The client was validated by OpenIddict and must exist.");
        var scopes = request.GetScopes();

        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application),
            Subject = subject.UserId.Value.ToString(),
            Type = AuthorizationTypes.Permanent,
            Status = Statuses.Valid,
            CreationDate = clock.GetUtcNow(),
        };
        descriptor.Scopes.UnionWith(scopes);
        var authorization = await authorizations.CreateAsync(descriptor);
        var sessionId = await authorizations.GetIdAsync(authorization);

        var principal = BuildPrincipal(subject, sessionId!, scopes);
        principal.SetAuthorizationId(sessionId);
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> Token(HttpContext http, IIdentityGrantService grants)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict server request is not available.");

        // Refresh (0024) and the Device link code (0028) arrive later.
        if (!request.IsAuthorizationCodeGrantType())
            return Error(Errors.UnsupportedGrantType, "The grant type is not supported yet.");

        // OpenIddict already validated the code, the client, the redirect_uri and the PKCE verifier.
        var authentication = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var code = authentication.Principal;
        if (code is null || !TryReadSubject(code, request.ClientId, out var stored))
            return Error(Errors.InvalidGrant, "The code is not valid.");

        // The user may have been deactivated, or had the stamp regenerated, between authorize and token.
        if (await grants.ValidateSessionAsync(stored, http.RequestAborted) is not GrantDecision.Granted granted)
            return Error(Errors.InvalidGrant, "The code is not valid.");

        var sessionId = code.GetClaim(IdentityClaims.Session) ?? code.GetAuthorizationId();
        var principal = BuildPrincipal(granted.Subject, sessionId!, code.GetScopes());
        if (code.GetAuthorizationId() is { } authorizationId)
            principal.SetAuthorizationId(authorizationId);
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> UserInfo(HttpContext http, GetCurrentUser currentUser)
    {
        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Principal is null || !Guid.TryParse(result.Principal.GetClaim(Claims.Subject), out var id))
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        var user = await currentUser.ExecuteAsync(id, http.RequestAborted);
        if (user is null)
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        return Results.Ok(new Dictionary<string, object?>
        {
            [Claims.Subject] = user.Id.ToString(),
            [Claims.PreferredUsername] = user.UserName,
            [Claims.Name] = user.DisplayName,
            [IdentityClaims.Role] = user.Role,
        });
    }

    /// <summary>The subject of the login cookie after validating it against the user, or <c>null</c> when there is no valid login.</summary>
    private static async Task<SessionSubject?> ReadLoginCookieAsync(HttpContext http, OpenIddictRequest request, IIdentityGrantService grants)
    {
        var cookie = await http.AuthenticateAsync(IdentityAuthentication.LoginCookieScheme);
        if (!cookie.Succeeded || cookie.Principal is null || !TryReadSubject(cookie.Principal, request.ClientId, out var subject))
            return null;
        return await grants.ValidateSessionAsync(subject, http.RequestAborted) is GrantDecision.Granted granted ? granted.Subject : null;
    }

    private static bool TryReadSubject(ClaimsPrincipal principal, string? clientId, out SessionSubject subject)
    {
        subject = null!;
        if (!Guid.TryParse(principal.FindFirst(IdentityClaims.Subject)?.Value, out var userId)
            || principal.FindFirst(IdentityClaims.Kind)?.Value != IdentityClaims.KindPwa
            || principal.FindFirst(IdentityClaims.SecurityStamp)?.Value is not { Length: > 0 } stamp
            || string.IsNullOrEmpty(clientId))
            return false;

        // The role in the cookie or the code is informative: ValidateSession returns the current one.
        _ = Enum.TryParse<GlobalRole>(principal.FindFirst(IdentityClaims.Role)?.Value, ignoreCase: true, out var role);
        subject = new SessionSubject(new UserId(userId), role, SessionKind.Pwa, null, new ClientId(clientId), stamp);
        return true;
    }

    private static ClaimsPrincipal BuildPrincipal(SessionSubject subject, string sessionId, IEnumerable<string> scopes)
    {
        var identity = new ClaimsIdentity("DeviceCloud", Claims.Name, Claims.Role);
        identity.AddClaim(new Claim(Claims.Subject, subject.UserId.Value.ToString()).SetDestinations(Destinations.AccessToken, Destinations.IdentityToken));
        identity.AddClaim(new Claim(IdentityClaims.Role, subject.Role.ToString().ToLowerInvariant()).SetDestinations(Destinations.AccessToken));
        identity.AddClaim(new Claim(IdentityClaims.Kind, IdentityClaims.KindPwa).SetDestinations(Destinations.AccessToken));
        identity.AddClaim(new Claim(IdentityClaims.Session, sessionId).SetDestinations(Destinations.AccessToken));
        identity.AddClaim(new Claim(IdentityClaims.SecurityStamp, subject.SecurityStamp));

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopes);
        return principal;
    }

    /// <summary>
    /// <c>/login?request=&lt;authorize path and query&gt;</c>. The PWA must only follow a <c>request</c> that starts with
    /// <c>/connect/authorize</c>: it is a relative path, never an arbitrary URL.
    /// </summary>
    private static IResult LoginRedirect(HttpContext http)
    {
        var query = http.Request.HasFormContentType
            ? QueryString.Create(http.Request.Form.SelectMany(p => p.Value.Select(v => KeyValuePair.Create(p.Key, v))))
            : http.Request.QueryString;
        var original = http.Request.PathBase + "/connect/authorize" + query;
        return Results.Redirect($"{IdentityAuthentication.LoginPagePath}?{IdentityAuthentication.LoginRequestParameter}={Uri.EscapeDataString(original)}");
    }

    private static IResult Error(string error, string description) =>
        Results.Forbid(
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
            }),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
