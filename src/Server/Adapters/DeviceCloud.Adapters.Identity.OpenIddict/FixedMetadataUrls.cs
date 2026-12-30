using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// With a fixed issuer, OpenIddict still builds the endpoint URLs of the discovery document from the request (scheme and Host).
/// The Host header must not influence the metadata (decision of the user, 2026-11-30): this handler rebases every advertised
/// URL onto the issuer, so the document is the same whatever URL was used to ask for it.
/// </summary>
internal sealed class FixedMetadataUrls : IOpenIddictServerHandler<HandleConfigurationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<HandleConfigurationRequestContext>()
            .UseSingletonHandler<FixedMetadataUrls>()
            .SetOrder(int.MaxValue - 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(HandleConfigurationRequestContext context)
    {
        context.TokenEndpointAuthenticationMethods.Add(OpenIddictConstants.ClientAuthenticationMethods.None);

        context.RevocationEndpointAuthenticationMethods.Add(OpenIddictConstants.ClientAuthenticationMethods.None);

        if (context.Issuer is not { } issuer)
            return ValueTask.CompletedTask;

        context.AuthorizationEndpoint = Rebase(context.AuthorizationEndpoint, issuer);
        context.TokenEndpoint = Rebase(context.TokenEndpoint, issuer);
        context.UserInfoEndpoint = Rebase(context.UserInfoEndpoint, issuer);
        context.RevocationEndpoint = Rebase(context.RevocationEndpoint, issuer);
        context.IntrospectionEndpoint = Rebase(context.IntrospectionEndpoint, issuer);
        context.EndSessionEndpoint = Rebase(context.EndSessionEndpoint, issuer);
        context.DeviceAuthorizationEndpoint = Rebase(context.DeviceAuthorizationEndpoint, issuer);
        context.PushedAuthorizationEndpoint = Rebase(context.PushedAuthorizationEndpoint, issuer);
        context.JsonWebKeySetEndpoint = Rebase(context.JsonWebKeySetEndpoint, issuer);
        return ValueTask.CompletedTask;
    }

    private static Uri? Rebase(Uri? endpoint, Uri issuer)
    {
        if (endpoint is null || !endpoint.IsAbsoluteUri)
            return endpoint;
        var builder = new UriBuilder(endpoint) { Scheme = issuer.Scheme, Host = issuer.Host, Port = issuer.IsDefaultPort ? -1 : issuer.Port };
        return builder.Uri;
    }
}
