using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// A refresh token that was already redeemed comes back: the whole Session is revoked (refresh and access tokens) and
/// <c>identity.session.reuse_detected</c> is audited. There is no grace for a Pwa or OAuthClient Session (Q33): the leeway of the
/// server options is 0 and, if it is ever raised, this handler honours it. The Device grace is issue 0029 and 0034. It runs right
/// before OpenIddict's own check, which still produces the <c>invalid_grant</c> answer.
/// </summary>
internal sealed class RefreshTokenReuseDetection(IOpenIddictTokenManager tokens, IOpenIddictAuthorizationManager authorizations,
    IIdentityGrantService grants, Microsoft.Extensions.Options.IOptionsMonitor<OpenIddictServerOptions> options, TimeProvider clock)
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
        if (context.Principal is not { } principal || principal.GetTokenType() != TokenTypeIdentifiers.RefreshToken)
            return;
        if (principal.GetTokenId() is not { } tokenId || await tokens.FindByIdAsync(tokenId, context.CancellationToken) is not { } token
            || !await tokens.HasStatusAsync(token, Statuses.Redeemed, context.CancellationToken))
            return;

        var leeway = options.CurrentValue.RefreshTokenReuseLeeway;
        if (leeway > TimeSpan.Zero && await tokens.GetRedemptionDateAsync(token, context.CancellationToken) is { } redeemed
            && redeemed + leeway > clock.GetUtcNow())
            return;

        if (!SessionClaims.TryReadSubject(principal, context.Request?.ClientId ?? FirstPartyClients.Pwa, out var subject)
            || SessionClaims.SessionOf(principal) is not { } session)
            return;

        // Present it again with the Session already closed and there is nothing new to say (and nothing to audit twice).
        if (await authorizations.FindByIdAsync(session.Value.ToString(), context.CancellationToken) is not { } authorization
            || !await authorizations.HasStatusAsync(authorization, Statuses.Valid, context.CancellationToken))
            return;

        await grants.OnRefreshTokenReuseDetectedAsync(session, subject, context.CancellationToken);
    }
}

/// <summary>
/// Every access token of a Session (Pwa, OAuthClient or Device) is validated against the user: the user must be Active and the
/// SecurityStamp the same; a Device Session also needs its Device not revoked. On failure the Session is revoked and the token is
/// rejected (401). On success the <c>dc_role</c> claim is replaced by the current role of the user (issue 0024, identity.md 6.5).
/// Tokens that carry no <c>dc_stamp</c> are not Sessions of this server (the minted ones of the test harness) and pass untouched.
/// </summary>
internal sealed class ValidateSessionOnAccessToken(IIdentityGrantService grants)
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
        if (!SessionClaims.TryReadSubject(principal, clientId, out var subject) || SessionClaims.SessionOf(principal) is not { } session)
            return;

        var decision = await grants.ValidateSessionAsync(subject, context.CancellationToken);
        if (decision is GrantDecision.Granted granted)
        {
            principal.SetClaim(IdentityClaims.Role, granted.Subject.Role.ToString().ToLowerInvariant());
            return;
        }

        await grants.OnSessionInvalidatedAsync(session, subject, ((GrantDecision.Denied)decision).Reason, context.CancellationToken);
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
