using System.Text.Json;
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
/// translates between OpenIddict and them. Issue 0023: authorization code with PKCE and userinfo. Issue 0024 adds the refresh
/// grant. The Device link code (0028) is not implemented yet.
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
        descriptor.Properties[SessionClaims.KindProperty] = JsonSerializer.SerializeToElement(SessionClaims.KindName(subject.Kind));
        var authorization = await authorizations.CreateAsync(descriptor);
        var sessionId = await authorizations.GetIdAsync(authorization);

        var principal = SessionClaims.BuildPrincipal(subject, sessionId!, scopes);
        principal.SetAuthorizationId(sessionId);
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> Token(HttpContext http, IIdentityGrantService grants)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict server request is not available.");

        // The Device link code (0028) arrives later.
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            return Error(Errors.UnsupportedGrantType, "The grant type is not supported yet.");

        // OpenIddict already validated the code or the refresh token, the client, the redirect_uri and the PKCE verifier. A refresh
        // token that was already redeemed never gets here: see RefreshTokenReuseDetection.
        var authentication = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var stored = authentication.Principal;
        if (stored is null || !SessionClaims.TryReadSubject(stored, request.ClientId, out var subject) || SessionClaims.SessionOf(stored) is not { } session)
            return Error(Errors.InvalidGrant, "The token is not valid.");

        // The user may have been deactivated, or had the stamp regenerated, since the code or the refresh token was issued; the
        // role is the current one, not the one the token carries.
        var decision = await grants.ValidateSessionAsync(subject, http.RequestAborted);
        if (decision is not GrantDecision.Granted granted)
        {
            if (request.IsRefreshTokenGrantType())
                await grants.OnSessionInvalidatedAsync(session, subject, ((GrantDecision.Denied)decision).Reason, http.RequestAborted);
            return Error(Errors.InvalidGrant, "The token is not valid.");
        }

        var principal = SessionClaims.BuildPrincipal(granted.Subject, session.Value.ToString(), stored.GetScopes());
        principal.SetAuthorizationId(session.Value.ToString());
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
        if (!cookie.Succeeded || cookie.Principal is null || !SessionClaims.TryReadSubject(cookie.Principal, request.ClientId, out var subject))
            return null;
        return await grants.ValidateSessionAsync(subject, http.RequestAborted) is GrantDecision.Granted granted ? granted.Subject : null;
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
