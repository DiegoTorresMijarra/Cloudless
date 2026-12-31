using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// A refresh token that was already redeemed comes back (identity.md 6.5, Q33, issue 0034). It is a legitimate retry only if the
/// Session is a <c>Device</c> one, the first redemption was less than <c>DeviceRefreshReuseLeeway</c> ago, the token was not superseded
/// and none of its successors was really redeemed (see <see cref="RefreshFamilySuccessors"/>); a <c>Pwa</c> or <c>OAuthClient</c> Session
/// uses <c>RefreshReuseLeeway</c> (0 by default). Anything else is reuse: the Session is revoked (refresh and access tokens), the
/// application is told once (<c>OnRefreshTokenReuseDetectedAsync</c>) and the request gets <c>invalid_grant</c>. It runs right before
/// OpenIddict's own check, whose leeway is the larger of both settings, and after <see cref="RefreshFamilyLock"/>.
/// </summary>
internal sealed class RefreshTokenReuseDetection(OidcDbContext db, IIdentityProvider provider, IIdentityGrantService grants,
    IIdentitySettings settings, TimeProvider clock)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateTokenContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ValidateTokenContext>()
            .UseScopedHandler<RefreshTokenReuseDetection>()
            .SetOrder(OpenIddictServerHandlers.Protection.ValidateTokenEntry.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateTokenContext context)
    {
        if (context.Principal is not { } principal || principal.GetTokenType() != TokenTypeIdentifiers.RefreshToken
            || !Guid.TryParse(principal.GetTokenId(), out var tokenId))
            return;
        var token = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Id == tokenId)
            .Select(t => new { t.Status, t.RedemptionDate, t.Properties })
            .SingleOrDefaultAsync(context.CancellationToken);
        if (token is null || token.Status != Statuses.Redeemed)
            return;

        if (!SessionClaims.TryReadSubject(principal, context.Request?.ClientId ?? FirstPartyClients.Pwa, out var subject)
            || SessionClaims.SessionOf(principal) is not { } session)
            return;

        if (!await IsReuseAsync(subject.Kind, token.RedemptionDate, token.Properties, context.CancellationToken))
            return; // a retry inside the grace: OpenIddict accepts it and RefreshFamilySuccessors supersedes the earlier successors

        // Present it again with the Session already closed and there is nothing new to say (and nothing to audit twice).
        if (await provider.RevokeSessionAsync(session, context.CancellationToken))
            await grants.OnRefreshTokenReuseDetectedAsync(session, subject, context.CancellationToken);
        context.Reject(Errors.InvalidToken, "The refresh token was already redeemed.");
    }

    private async Task<bool> IsReuseAsync(SessionKind kind, DateTime? redemption, string? properties, CancellationToken ct)
    {
        var leeway = kind == SessionKind.Device ? settings.Current.DeviceRefreshReuseLeeway : settings.Current.RefreshReuseLeeway;
        if (leeway <= TimeSpan.Zero || redemption is not { } redeemed
            || new DateTimeOffset(DateTime.SpecifyKind(redeemed, DateTimeKind.Utc)) + leeway <= clock.GetUtcNow())
            return true;

        var family = RefreshFamilySuccessors.Read(properties);
        if (family.Superseded)
            return true;
        if (family.Successors.Count == 0)
            return false;
        var successors = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => family.Successors.Contains(t.Id))
            .Select(t => new { t.Status, t.Properties })
            .ToListAsync(ct);
        // A successor that was redeemed without being superseded by a retry was really used: the chain moved on.
        return successors.Any(s => s.Status != Statuses.Valid && !RefreshFamilySuccessors.Read(s.Properties).Superseded);
    }
}

/// <summary>The request in course, only when its endpoint is the MCP resource.</summary>
internal static class McpRequest
{
    public static HttpContext? Of(OpenIddictValidationEvents.ValidateTokenContext context)
    {
        var http = context.Transaction.GetHttpRequest()?.HttpContext;
        return http?.GetEndpoint()?.Metadata.GetMetadata<McpResourceEndpoint>() is null ? null : http;
    }
}

/// <summary>
/// What the MCP resource asks of an access token (identity.md 15.3): an OAuthClient Session, <c>dc.mcp</c>, the audience of a configured
/// <c>PublicUrl</c> and a live grant, from the <c>Authorization</c> header only. It goes before the entries of the token are looked up and
/// it revokes nothing: a token at the wrong door stays good at its own.
/// </summary>
internal sealed class ValidateMcpAccessToken(IClientGrantRepository grants, IIdentitySettings settings)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ValidateTokenContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } =
        OpenIddictValidationHandlerDescriptor.CreateBuilder<OpenIddictValidationEvents.ValidateTokenContext>()
            .UseScopedHandler<ValidateMcpAccessToken>()
            .SetOrder(OpenIddictValidationHandlers.Protection.ValidateTokenEntry.Descriptor.Order - 1)
            .SetType(OpenIddictValidationHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ValidateTokenContext context)
    {
        if (McpRequest.Of(context) is not { } http || context.Principal is not { } principal)
            return;

        var headers = http.Request.Headers.Authorization;
        var reason = headers.Count != 1 || !string.Equals(headers[0], $"Bearer {context.Token}", StringComparison.OrdinalIgnoreCase)
                ? McpRefusal.InvalidToken
            : principal.FindFirst(IdentityClaims.Kind)?.Value != IdentityClaims.KindOAuthClient ? McpRefusal.WrongAudience
            : !principal.HasScope(McpResources.Scope)
                || !principal.GetAudiences().Any(a => McpResources.Match(a, settings.Current.PublicUrls) is not null) ? McpRefusal.WrongAudience
            : !Guid.TryParse(principal.FindFirst(IdentityClaims.GrantId)?.Value, out var id)
                || await grants.GetAsync(new ClientGrantId(id), context.CancellationToken) is not { IsRevoked: false } ? McpRefusal.NoGrant
            : null;
        if (reason is null)
            return;

        http.Items[typeof(McpRefusal)] = new McpRefusal(reason, UserId: NoteMcpSubject.Of(principal));
        context.Reject(Errors.InvalidToken, "The token is not valid for the MCP resource.");
    }
}

/// <summary>
/// Once the signature is good, the refusal knows whose token it was, also when OpenIddict itself rejects it later (expired, revoked entry).
/// The later handlers overwrite it with their own reason.
/// </summary>
internal sealed class NoteMcpSubject : IOpenIddictValidationHandler<OpenIddictValidationEvents.ValidateTokenContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } =
        OpenIddictValidationHandlerDescriptor.CreateBuilder<OpenIddictValidationEvents.ValidateTokenContext>()
            .UseSingletonHandler<NoteMcpSubject>()
            .SetOrder(OpenIddictValidationHandlers.Protection.ValidateIdentityModelToken.Descriptor.Order + 1)
            .SetType(OpenIddictValidationHandlerType.Custom)
            .Build();

    public static Guid? Of(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(OpenIddictConstants.Claims.Subject)?.Value, out var id) ? id : null;

    public ValueTask HandleAsync(OpenIddictValidationEvents.ValidateTokenContext context)
    {
        if (McpRequest.Of(context) is { } http && context.Principal is { } principal)
            http.Items[typeof(McpRefusal)] = new McpRefusal(McpRefusal.InvalidToken, UserId: Of(principal));
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Every access token of a Session (Pwa, OAuthClient or Device) is validated against the user: the user must be Active and the
/// SecurityStamp the same; a Device Session also needs its Device not revoked and to be its credential (Q64). On failure the
/// Session is revoked and the token is rejected (401). On success the <c>dc_role</c> claim is replaced by the current role of the user (issue 0024, identity.md 6.5).
/// It fails closed (final review of E1): an access token without a known <c>dc_kind</c>, without <c>dc_stamp</c> (except a Device,
/// whose credential is its current Session) or without a real Session (the authorization entry, already validated by OpenIddict)
/// is rejected with <c>invalid_token</c>; there is no Session to revoke then.
/// </summary>
internal sealed class ValidateSessionOnAccessToken(IIdentityGrantService grants, IIdentityProvider provider)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ValidateTokenContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } =
        OpenIddictValidationHandlerDescriptor.CreateBuilder<OpenIddictValidationEvents.ValidateTokenContext>()
            .UseScopedHandler<ValidateSessionOnAccessToken>()
            .SetOrder(OpenIddictValidationHandlers.Protection.ValidateAuthorizationEntry.Descriptor.Order + 1)
            .SetType(OpenIddictValidationHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ValidateTokenContext context)
    {
        if (context.Principal is not { } principal)
            return;
        var clientId = principal.GetPresenters().FirstOrDefault() ?? FirstPartyClients.Pwa;
        if (!SessionClaims.TryReadSubject(principal, clientId, out var subject, stampOptionalForDevice: true)
            || !Guid.TryParse(principal.GetAuthorizationId(), out var authorization))
        {
            context.Reject(Errors.InvalidToken, "The token is not a Session of this server.");
            return;
        }
        // A token issued for the MCP resource is never a credential of the REST API (identity.md 15.3); on /mcp itself
        // ValidateMcpAccessToken has already required it.
        var http = McpRequest.Of(context);
        if (http is null && SessionClaims.IsForMcp(principal))
        {
            context.Reject(Errors.InvalidToken, "The token is for the MCP resource.");
            return;
        }
        // A third-party client reaches the API only with dc.api: signing the user in (openid) is not access to their data.
        if (http is null && subject.Kind == SessionKind.OAuthClient && !principal.HasScope(FirstPartyClients.ApiScope))
        {
            context.Reject(Errors.InvalidToken, "The token does not have access to the API.");
            return;
        }
        var session = new SessionId(authorization);
        subject = subject with { Session = session };

        var decision = await grants.ValidateSessionAsync(subject, context.CancellationToken);
        if (decision is GrantDecision.Granted granted)
        {
            principal.SetClaim(IdentityClaims.Role, granted.Subject.Role.ToString().ToLowerInvariant());
            if (granted.Subject.Grant is { } grant)
            {
                // The scope of this request is the one stored now, never one carried by the token.
                principal.SetClaim(IdentityClaims.ClientId, subject.ClientId.Value);
                principal.SetClaims(IdentityClaims.ScopeNode, [.. grant.Scope.ScopeNodeIds.Select(n => n.ToString())]);
                principal.SetClaims(IdentityClaims.ScopeAction, [.. grant.Scope.ScopeActions.Select(a => a.Value)]);
                principal.SetClaim(IdentityClaims.RequireOutOfBandApproval, grant.RequireOutOfBandApproval ? "true" : null);
            }
            return;
        }

        // The adapter closes the Session itself (the contract of IIdentityProvider); the application then audits it.
        await provider.RevokeSessionAsync(session, context.CancellationToken);
        await grants.OnSessionInvalidatedAsync(session, subject, ((GrantDecision.Denied)decision).Reason, context.CancellationToken);
        if (http is not null)
        {
            var reason = ((GrantDecision.Denied)decision).Reason switch
            {
                GrantDenialReason.UserNotActive => McpRefusal.UserInactive,
                GrantDenialReason.ClientGrantMissing => McpRefusal.NoGrant,
                _ => McpRefusal.InvalidToken,
            };
            http.Items[typeof(McpRefusal)] = new McpRefusal(reason, UserId: subject.UserId.Value);
        }
        context.Reject(Errors.InvalidToken, "The session of the token is not valid anymore.");
    }
}

/// <summary>
/// <c>POST /connect/revoke</c>: revoking a token ends its whole Session (ADR-0008), so the refresh token and the access tokens of
/// the family die together. Runs before OpenIddict revokes the token itself.
/// </summary>
internal sealed class RevokeSessionOnTokenRevocation(IIdentityGrantService grants)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleRevocationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.HandleRevocationRequestContext>()
            .UseScopedHandler<RevokeSessionOnTokenRevocation>()
            .SetOrder(OpenIddictServerHandlers.Revocation.RevokeToken.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleRevocationRequestContext context)
    {
        if (context.GenericTokenPrincipal is not { } principal || SessionClaims.SessionOf(principal) is not { } session
            || !Guid.TryParse(principal.GetClaim(Claims.Subject), out var user))
            return;

        await grants.OnTokenRevokedAsync(session, new UserId(user), context.CancellationToken);
    }
}

/// <summary>
/// The token response of a Device Session carries <c>device_id</c> next to the OAuth fields (issue 0028, identity.md 6.6): the link
/// and every refresh. It reads the <c>dc_device</c> claim of the principal that is being signed in.
/// </summary>
internal sealed class AttachDeviceIdToTokenResponse : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public const string ParameterName = "device_id";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseSingletonHandler<AttachDeviceIdToTokenResponse>()
            .SetOrder(OpenIddictServerHandlers.AttachCustomSignInParameters.Descriptor.Order + 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (context.EndpointType == OpenIddictServerEndpointType.Token && context.Principal?.FindFirst(IdentityClaims.Device)?.Value is { Length: > 0 } device)
            context.Response[ParameterName] = device;
        return default;
    }
}
