using System.Text.Json;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// Passthrough endpoints. The rules live in <c>IIdentityGrantService</c> and the use cases of the Identity module; this class only
/// translates between OpenIddict and them. Issue 0023: authorization code with PKCE and userinfo. Issue 0024 adds the refresh
/// grant. Issue 0028 adds the Device link code grant.
/// </summary>
internal static class OidcEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints, string? tokenRateLimitPolicy)
    {
        // GET only: the PWA navigates to it. A POST (a cross-site form carrying the login cookie) is 405 (final review of E1).
        endpoints.MapGet("/connect/authorize", Authorize);
        var token = endpoints.MapPost("/connect/token", Token);
        if (tokenRateLimitPolicy is not null)
            token.RequireRateLimiting(tokenRateLimitPolicy);
        // OpenIddict answers revocation inside the authentication middleware; the route exists to carry the rate limit,
        // since a client secret can be guessed against it too (identity.md 15.9).
        if (tokenRateLimitPolicy is not null)
            endpoints.MapPost("/connect/revoke", () => Results.BadRequest()).AllowAnonymous().ExcludeFromDescription()
                .RequireRateLimiting(tokenRateLimitPolicy);
        endpoints.MapMethods("/connect/userinfo", ["GET", "POST"], UserInfo);
        ConsentEndpoints.Map(endpoints);
    }

    /// <summary>
    /// Without the login cookie the browser goes to the PWA login page carrying the original request; with it, a Session (an
    /// OpenIddict authorization entry) is created and the code is issued: Pwa for the first-party clients and OAuthClient for the
    /// registered ones, which also need the consent of the user (issue 0032). The cookie is re-validated every time.
    /// </summary>
    private static async Task<IResult> Authorize(HttpContext http, IIdentityGrantService grants,
        IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens,
        IConsentTickets tickets, TimeProvider clock, IIdentitySettings settings)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict server request is not available.");

        var application = await applications.FindByClientIdAsync(request.ClientId!, http.RequestAborted)
            ?? throw new InvalidOperationException("The client was validated by OpenIddict and must exist.");
        var (thirdParty, disabled) = await ThirdPartyClients.StateOfAsync(applications, application, http.RequestAborted);
        var scopes = request.GetScopes();

        // The kind of the Session is decided here from the client, never read from the cookie.
        if (!thirdParty && request.ClientId is not (FirstPartyClients.Pwa or FirstPartyClients.Android))
            return Error(Errors.UnauthorizedClient, "This client cannot use the authorization endpoint.");
        if (disabled)
            return Error(Errors.UnauthorizedClient, "This client is disabled.");
        if (thirdParty && !await ThirdPartyClients.AllowsScopesAsync(applications, application, scopes, http.RequestAborted))
            return Error(Errors.InvalidScope, "The client is not allowed to request those scopes.");
        // Answered here and not through OpenIddict, which would send the error to the very redirect_uri that is refused.
        if (thirdParty && !await ThirdPartyClients.AllowsRedirectUriAsync(applications, application, request.RedirectUri, http.RequestAborted))
            return Results.Text("error:invalid_request\nerror_description:The redirect_uri is not registered for this client.\n",
                statusCode: StatusCodes.Status400BadRequest);

        // dc.mcp is a third party's way into /mcp: alone among the API scopes and always for one MCP resource of this server.
        string? resource = null;
        var resources = request.GetResources();
        if (scopes.Contains(McpResources.Scope))
        {
            resource = resources.Length == 1 ? McpResources.Match(resources[0], settings.Current.PublicUrls) : null;
            if (resource is null)
                return Error(Errors.InvalidTarget, "dc.mcp requires the resource parameter with the MCP address of this server.");
        }
        else if (resources.Length > 0)
        {
            return Error(Errors.InvalidTarget, "A resource can only be requested with dc.mcp.");
        }

        var subject = await ReadLoginCookieAsync(http, request, grants, thirdParty ? SessionKind.OAuthClient : SessionKind.Pwa);
        if (subject is null)
        {
            if (request.HasPromptValue(PromptValues.None))
                return Error(Errors.LoginRequired, "The user is not signed in.");
            return LoginRedirect(http);
        }

        var applicationId = await applications.GetIdAsync(application, http.RequestAborted);
        if (thirdParty)
        {
            // The Session of a third party carries the grant it lives under: without a live one that covers the request no code is
            // issued, whatever the answer or the remembered approval says (identity.md 15.2).
            var grant = await grants.FindLiveGrantAsync(subject.UserId, new ClientId(request.ClientId!), http.RequestAborted);
            var covered = grant is not null && !request.GetScopes().Except(grant.GrantedScopes).Any();
            if (RequireConsent(http, request, subject, covered, resource, tickets) is { } pending)
                return pending;
            // RequireConsent only lets a covered request through; without a grant there is still nothing to issue under.
            if (grant is null)
                return AskConsent(http, request, subject, resource, tickets);
            subject = subject with { GrantId = grant.Id.Value };
        }

        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId,
            Subject = subject.UserId.Value.ToString(),
            Type = AuthorizationTypes.Permanent,
            Status = Statuses.Valid,
            CreationDate = clock.GetUtcNow(),
        };
        descriptor.Scopes.UnionWith(scopes);
        descriptor.Properties[SessionClaims.KindProperty] = JsonSerializer.SerializeToElement(SessionClaims.KindName(subject.Kind));
        if (subject.GrantId is { } grantId)
            descriptor.Properties[SessionClaims.GrantProperty] = JsonSerializer.SerializeToElement(grantId.ToString());
        var authorization = await authorizations.CreateAsync(descriptor);
        var sessionId = await authorizations.GetIdAsync(authorization);

        var principal = SessionClaims.BuildPrincipal(subject, sessionId!, scopes);
        principal.SetAuthorizationId(sessionId);
        if (resource is not null)
            principal.SetResources(resource);
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// <c>null</c> when the user consents to exactly this request: either now (the answer of <c>POST /api/auth/consent</c> comes in
    /// <c>dc_consent</c> and is bound to the user and to the rest of the query string: client, redirect_uri, scopes, PKCE and state)
    /// or before: the grant in force is what is remembered, only for an https redirect_uri (any local program can listen on loopback,
    /// RFC 8252 8.6). Both need <paramref name="covered"/>: a live grant that holds
    /// the requested scopes. Otherwise, what the client or the browser must get.
    /// </summary>
    private static IResult? RequireConsent(HttpContext http, OpenIddictRequest request, SessionSubject subject,
        bool covered, string? resource, IConsentTickets tickets)
    {
        if (string.IsNullOrEmpty(request.RedirectUri))
            return Error(Errors.InvalidRequest, "The redirect_uri parameter is required.");

        var parts = (http.Request.QueryString.Value ?? "").TrimStart('?').Split('&');
        const string prefix = GrantConsent.AnswerParameter + "=";
        var query = string.Join('&', parts.Where(p => !p.StartsWith(prefix, StringComparison.Ordinal)));
        var answer = parts.FirstOrDefault(p => p.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];

        var decision = answer is null ? null : tickets.ReadDecision(Uri.UnescapeDataString(answer));
        if (decision is not null && decision.UserId == subject.UserId && decision.QueryHash == ConsentDecision.HashOf(query))
        {
            if (!decision.Approved)
                return Error(Errors.AccessDenied, "The user denied the request.");
            if (covered)
                return null;
        }

        if (covered && !request.HasPromptValue(PromptValues.Consent) && ThirdPartyClients.IsHttps(request.RedirectUri))
            return null;
        return AskConsent(http, request, subject, resource, tickets);
    }

    private static IResult AskConsent(HttpContext http, OpenIddictRequest request, SessionSubject subject, string? resource, IConsentTickets tickets)
    {
        if (request.HasPromptValue(PromptValues.None))
            return Error(Errors.ConsentRequired, "The user has not consented to the request.");

        var parts = (http.Request.QueryString.Value ?? "").TrimStart('?').Split('&');
        var query = string.Join('&', parts.Where(p => !p.StartsWith(GrantConsent.AnswerParameter + "=", StringComparison.Ordinal)));
        var requestId = tickets.IssueRequest(new ConsentRequest(subject.UserId, subject.SecurityStamp, new ClientId(request.ClientId!),
            request.RedirectUri!, [.. request.GetScopes()], query, resource));
        return Results.Redirect($"{ConsentPagePath}?requestId={Uri.EscapeDataString(requestId)}");
    }

    private const string ConsentPagePath = "/consent";

    private static async Task<IResult> Token(HttpContext http, IIdentityGrantService grants, IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations, IIdentitySettings settings, IIdentityProvider provider,
        TimeProvider clock)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict server request is not available.");

        if (request.GrantType == FirstPartyClients.DeviceLinkGrantType)
            return await LinkDevice(http, request, grants, applications, authorizations, settings, clock);
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            return Error(Errors.UnsupportedGrantType, "The grant type is not supported.");

        // OpenIddict already validated the code or the refresh token, the client, the redirect_uri and the PKCE verifier. A refresh
        // token that was already redeemed only gets here as a retry inside the grace of a Device: see RefreshTokenReuseDetection.
        var authentication = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var stored = authentication.Principal;
        if (stored is null || !SessionClaims.TryReadSubject(stored, request.ClientId, out var subject) || SessionClaims.SessionOf(stored) is not { } session)
            return Error(Errors.InvalidGrant, "The token is not valid.");

        // A disabled client gets nothing more, not even for a code or a refresh token issued before (issue 0032); nor does a
        // third-party client get again a scope it no longer has.
        var client = await applications.FindByClientIdAsync(request.ClientId!, http.RequestAborted);
        if (client is not null)
        {
            var (thirdParty, disabled) = await ThirdPartyClients.StateOfAsync(applications, client, http.RequestAborted);
            if (disabled || (thirdParty && !await ThirdPartyClients.AllowsScopesAsync(applications, client, stored.GetScopes(), http.RequestAborted)))
                return Error(Errors.InvalidGrant, "The token is not valid.");
        }

        // Refused before signing in, so neither the code nor the refresh token is redeemed (RFC 8707 2.2). Compared here: the
        // resource is mandatory for the code and, when absent from a refresh, the one of the Session stays.
        var authorized = stored.GetResources();
        var asked = request.GetResources();
        var sameResource = asked.Length == 0
            ? authorized.Length == 0 || request.IsRefreshTokenGrantType()
            : asked.Length == 1 && authorized.Length == 1
                && McpResources.Match(asked[0], settings.Current.PublicUrls) == authorized[0];
        if (!sameResource)
            return Error(Errors.InvalidTarget, "The resource is not the one that was authorized.");

        // The user may have been deactivated, or had the stamp regenerated, since the code or the refresh token was issued; the
        // role is the current one, not the one the token carries.
        var decision = await grants.ValidateSessionAsync(subject, http.RequestAborted);
        if (decision is not GrantDecision.Granted granted)
        {
            if (request.IsRefreshTokenGrantType())
            {
                // The adapter closes the Session itself (the contract of IIdentityProvider); the application then audits it.
                await provider.RevokeSessionAsync(session, http.RequestAborted);
                await grants.OnSessionInvalidatedAsync(session, subject, ((GrantDecision.Denied)decision).Reason, http.RequestAborted);
            }
            return Error(Errors.InvalidGrant, "The token is not valid.");
        }

        var principal = SessionClaims.BuildPrincipal(granted.Subject, session.Value.ToString(), stored.GetScopes());
        principal.SetAuthorizationId(session.Value.ToString());
        principal.SetResources(authorized);
        if (granted.Subject.Kind == SessionKind.Device)
        {
            principal.SetRefreshTokenLifetime(settings.Current.DeviceRefreshLifetime);
            if (request.IsRefreshTokenGrantType())
                await grants.OnSessionRefreshedAsync(granted.Subject, http.RequestAborted);
        }
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// <c>urn:devicecloud:params:oauth:grant-type:device_link_code</c> (identity.md 6.6): the application decides (the code is consumed and the
    /// Device is created); then the Device Session is created as an OpenIddict authorization entry, whose id becomes the credential of the
    /// Device. A bad <c>device_name</c> or <c>platform</c> is <c>invalid_request</c> and the code is not consumed; every other failure is
    /// the same <c>invalid_grant</c>.
    /// </summary>
    private static async Task<IResult> LinkDevice(HttpContext http, OpenIddictRequest request, IIdentityGrantService grants,
        IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations, IIdentitySettings settings,
        TimeProvider clock)
    {
        var address = http.Connection.RemoteIpAddress?.ToString();
        var redemption = new DeviceLinkRedemption((string?)request[LinkCodeParameter], (string?)request[DeviceNameParameter], (string?)request[PlatformParameter],
            new ClientId(request.ClientId!), address);
        var decision = await grants.RedeemDeviceLinkCodeAsync(redemption, http.RequestAborted);
        if (decision is not GrantDecision.Granted granted)
            return ((GrantDecision.Denied)decision).Reason == GrantDenialReason.InvalidRequest
                ? Error(Errors.InvalidRequest, "The device_name (1 to 64 characters) or the platform (android, windows or linux) is not valid.")
                : Error(Errors.InvalidGrant, "The code is not valid.");

        // A Device always gets a refresh token: without it the credential would die with the first access token.
        var scopes = request.GetScopes().Union([Scopes.OfflineAccess, FirstPartyClients.ApiScope]).ToList();
        var application = await applications.FindByClientIdAsync(request.ClientId!, http.RequestAborted)
            ?? throw new InvalidOperationException("The client was validated by OpenIddict and must exist.");
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application, http.RequestAborted),
            Subject = granted.Subject.UserId.Value.ToString(),
            Type = AuthorizationTypes.Permanent,
            Status = Statuses.Valid,
            CreationDate = clock.GetUtcNow(),
        };
        descriptor.Scopes.UnionWith(scopes);
        descriptor.Properties[SessionClaims.KindProperty] = JsonSerializer.SerializeToElement(SessionClaims.KindName(granted.Subject.Kind));
        descriptor.Properties[SessionClaims.DeviceProperty] = JsonSerializer.SerializeToElement(granted.Subject.DeviceId!.Value.Value.ToString());
        var authorization = await authorizations.CreateAsync(descriptor, http.RequestAborted);
        var sessionId = (await authorizations.GetIdAsync(authorization, http.RequestAborted))!;

        // The Session is the credential of the Device. If another exchange or a revocation got there first, this Session must not live.
        if (!await grants.OnDeviceSessionIssuedAsync(granted.Subject.DeviceId.Value, new SessionId(Guid.Parse(sessionId)), granted.Relinked, address, http.RequestAborted))
        {
            await authorizations.TryRevokeAsync(authorization, http.RequestAborted);
            return Error(Errors.InvalidGrant, "The code is not valid.");
        }

        var principal = SessionClaims.BuildPrincipal(granted.Subject, sessionId, scopes);
        principal.SetAuthorizationId(sessionId);
        principal.SetRefreshTokenLifetime(settings.Current.DeviceRefreshLifetime);

        // Whose account the Device now belongs to, so the client can say it (identity.md 14.3). Only the link and the relink carry it.
        // It comes with the decision: reading it here, with the code already consumed, could leave the client without tokens.
        var parameters = new Dictionary<string, object?>();
        if (granted.Owner is { } owner)
        {
            parameters[OwnerUserNameParameter] = owner.UserName;
            parameters[OwnerDisplayNameParameter] = owner.DisplayName;
        }
        return Results.SignIn(principal, new AuthenticationProperties(new Dictionary<string, string?>(), parameters),
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private const string LinkCodeParameter = "link_code";
    private const string DeviceNameParameter = "device_name";
    private const string PlatformParameter = "platform";
    private const string OwnerUserNameParameter = "dc_owner_user_name";
    private const string OwnerDisplayNameParameter = "dc_owner_display_name";

    private static async Task<IResult> UserInfo(HttpContext http, GetCurrentUser currentUser)
    {
        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (result.Principal is not null && SessionClaims.IsForMcp(result.Principal))
            return Results.Challenge(
                new AuthenticationProperties(new Dictionary<string, string?> { [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidToken }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        if (!result.Succeeded || result.Principal is null
            || !Guid.TryParse(result.Principal.GetClaim(Claims.Subject), out var id))
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        var user = await currentUser.ExecuteAsync(id, http.RequestAborted);
        if (user is null)
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        // A third-party client learns only what the user consented: the name with profile, and never the role. An unknown presenter is a third party.
        var firstParty = result.Principal.GetPresenters().FirstOrDefault() is FirstPartyClients.Pwa or FirstPartyClients.Android or FirstPartyClients.Agent;
        var claims = new Dictionary<string, object?> { [Claims.Subject] = user.Id.ToString() };
        if (firstParty || result.Principal.HasScope(Scopes.Profile))
        {
            claims[Claims.PreferredUsername] = user.UserName;
            claims[Claims.Name] = user.DisplayName;
        }

        if (firstParty)
            claims[IdentityClaims.Role] = user.Role;
        return Results.Ok(claims);
    }

    /// <summary>The subject of the login cookie after validating it against the user, or <c>null</c> when there is no valid login.</summary>
    private static async Task<SessionSubject?> ReadLoginCookieAsync(HttpContext http, OpenIddictRequest request, IIdentityGrantService grants,
        SessionKind kind)
    {
        var cookie = await http.AuthenticateAsync(IdentityAuthentication.LoginCookieScheme);
        if (!cookie.Succeeded || cookie.Principal is null || !SessionClaims.TryReadSubject(cookie.Principal, request.ClientId, out var read))
            return null;
        // Only the user, the stamp and the credential version come from the cookie; the kind comes from the client (decided by Authorize).
        // The cookie is the login of the user, not a Session of the client: it is validated as such (no grant yet).
        var subject = read with
        {
            Kind = SessionKind.Pwa,
            DeviceId = null,
            Session = null,
            CredentialVersion = cookie.Principal.FindFirst(IdentityClaims.CredentialVersion)?.Value ?? "",
        };
        return await grants.ValidateSessionAsync(subject, http.RequestAborted) is GrantDecision.Granted granted ? granted.Subject with { Kind = kind } : null;
    }

    /// <summary>
    /// <c>/login?request=&lt;authorize path and query&gt;</c>. The PWA must only follow a <c>request</c> that starts with
    /// <c>/connect/authorize</c>: it is a relative path, never an arbitrary URL.
    /// </summary>
    private static IResult LoginRedirect(HttpContext http)
    {
        var original = http.Request.PathBase + "/connect/authorize" + http.Request.QueryString;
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
