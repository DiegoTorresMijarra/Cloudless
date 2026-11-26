using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// A token request with a wrong <c>code_verifier</c> is rejected by OpenIddict (<c>invalid_grant</c>) but leaves the code
/// redeemable, because a code is only redeemed when a sign-in succeeds. The scenario of issue 0023 demands the code becomes
/// unusable, so this handler runs right before OpenIddict's own check and revokes the code when the verifier does not match.
/// The built-in handler still produces the response.
/// </summary>
internal sealed class BurnCodeOnWrongVerifier(IOpenIddictTokenManager tokens, ILogger<BurnCodeOnWrongVerifier> logger)
    : IOpenIddictServerHandler<ValidateTokenRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateTokenRequestContext>()
            .UseScopedHandler<BurnCodeOnWrongVerifier>()
            .SetOrder(OpenIddictServerHandlers.Exchange.ValidateCodeVerifier.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(ValidateTokenRequestContext context)
    {
        if (!context.Request.IsAuthorizationCodeGrantType() || context.AuthorizationCodePrincipal is not { } code)
            return;
        if (code.GetClaim(Claims.Private.CodeChallenge) is not { Length: > 0 } challenge)
            return;

        var verifier = context.Request.CodeVerifier;
        var matches = verifier is { Length: > 0 } &&
            CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))),
                Encoding.ASCII.GetBytes(challenge));
        if (matches)
            return;

        if (code.GetTokenId() is { } id && await tokens.FindByIdAsync(id) is { } token)
        {
            await tokens.TryRevokeAsync(token);
            logger.LogWarning("An authorization code was revoked after a token request with a wrong code_verifier.");
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
