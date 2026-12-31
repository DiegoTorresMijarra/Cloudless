using Microsoft.AspNetCore.Routing;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Api.Security;

/// <summary>
/// Authentication of opaque Tokens (<c>dc_ak_…</c> / <c>dc_ai_…</c>, identity.md 6.1 and 6.7). The Host composes the policy scheme that sends a bearer
/// with those prefixes here; this assembly knows nothing about the authorization server.
/// </summary>
public static class OpaqueTokenAuthentication
{
    public const string Scheme = "DeviceCloud.OpaqueToken";

    public static AuthenticationBuilder AddOpaqueTokens(this AuthenticationBuilder builder) =>
        builder.AddScheme<AuthenticationSchemeOptions, OpaqueTokenHandler>(Scheme, displayName: null, configureOptions: null);

    /// <summary>Whether the request carries a bearer that looks like an opaque Token (the policy scheme chooses by this).</summary>
    public static bool IsOpaqueTokenRequest(HttpContext context) => TokenBearer.HasTokenMarker(BearerOf(context));

    /// <summary>
    /// Ends with the <c>401</c> any request that carries a live <c>dc_ai_</c> Token outside the MCP resource (identity.md 15.3, U1). Refusing
    /// it in the handler is not enough: anonymous routes never challenge, and some protected ones answer a bare <c>401</c> of their own.
    /// Goes after routing and authentication.
    /// </summary>
    public static IApplicationBuilder UseTokenKindRestriction(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (IsOpaqueTokenRequest(context)
            && !IsMcpOwn(context) // the MCP resource answers for itself
            && (await context.AuthenticateAsync(Scheme)).Failure?.Message == IdentityErrorCodes.TokenKindNotAllowed)
        {
            await context.ChallengeAsync(Scheme);
            return;
        }

        await next(context);
    });

    /// <summary>
    /// The MCP endpoint, its public metadata and what routing answers under <c>/mcp</c> without a route of the application (405, 415, 404):
    /// none of it is REST.
    /// </summary>
    internal static bool IsMcpOwn(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<McpResourceEndpoint>() is not null) return true;
        if (context.Request.Path.Equals(McpResourceEndpoint.MetadataPath, StringComparison.OrdinalIgnoreCase)) return true;
        return endpoint is not RouteEndpoint && context.Request.Path.StartsWithSegments(McpResourceEndpoint.Path);
    }

    internal static string? BearerOf(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..].Trim() : null;
    }
}

internal sealed class OpaqueTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var bearer = OpaqueTokenAuthentication.BearerOf(Context);
        if (!TokenBearer.HasTokenMarker(bearer)) return AuthenticateResult.NoResult();

        var acceptsAi = OpaqueTokenAuthentication.IsMcpOwn(Context);
        var validation = await Context.RequestServices.GetRequiredService<ValidateToken>()
            .ExecuteAsync(bearer, acceptsAi, Context.Connection.RemoteIpAddress?.ToString(), Context.RequestAborted);
        var (principal, errorCode) = validation;
        if (acceptsAi && validation.McpRefusal is { } refusal) Context.Items[typeof(McpRefusal)] = refusal;
        if (principal is null) return AuthenticateResult.Fail(errorCode!); // the message never carries the token

        var claims = new List<Claim>
        {
            new(IdentityClaims.Subject, principal.UserId.ToString()),
            new(IdentityClaims.Kind, IdentityClaims.KindToken),
            new(IdentityClaims.Token, principal.PrincipalId.ToString()),
            new(IdentityClaims.Role, principal.Role.ToString().ToLowerInvariant()),
        };
        claims.AddRange(principal.Scope!.ScopeNodeIds.Select(n => new Claim(IdentityClaims.ScopeNode, n.ToString())));
        claims.AddRange(principal.Scope.ScopeActions.Select(a => new Claim(IdentityClaims.ScopeAction, a)));
        if (principal.RequireOutOfBandApproval)
            claims.Add(new Claim(IdentityClaims.RequireOutOfBandApproval, "true"));
        if (principal.CredentialExpiresAt is { } expires)
            claims.Add(new Claim(IdentityClaims.CredentialExpiresAt, expires.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
        if (principal.TokenKind is { } kind)
            claims.Add(new Claim(IdentityClaims.TokenKind, kind.ToString()));
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // The OAuth error stays invalid_token; the body tells a live ai Token apart from a credential that is not valid.
        var failure = (await HandleAuthenticateOnceSafeAsync()).Failure?.Message;
        var code = failure == IdentityErrorCodes.TokenKindNotAllowed ? failure : IdentityErrorCodes.InvalidToken;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The token is not valid",
            extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(Context);
    }
}
