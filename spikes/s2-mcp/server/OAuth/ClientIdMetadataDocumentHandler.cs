using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.OAuth;

/// <summary>
/// OpenIddict 7.9.0 has no Client ID Metadata Documents support. This handler runs before the built-in
/// client validation and materializes the document as an ordinary public client in the store.
/// </summary>
public sealed class ClientIdMetadataDocumentHandler(
    IClientMetadataFetcher fetcher,
    ClientRegistry registry,
    ILogger<ClientIdMetadataDocumentHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ValidateAuthorizationRequestContext>()
            .UseScopedHandler<ClientIdMetadataDocumentHandler>()
            .SetOrder(int.MinValue + 100_000)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateAuthorizationRequestContext context)
    {
        if (context.ClientId is not { } clientId
            || !Uri.TryCreate(clientId, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        try
        {
            var document = await fetcher.FetchAsync(url, context.CancellationToken);
            await registry.SaveMetadataClientAsync(clientId, document, context.CancellationToken);
        }
        catch (ClientMetadataRejectedException exception)
        {
            logger.LogWarning("Client ID Metadata Document rejected: {Reason}", exception.Message);
            context.Reject(Errors.InvalidRequest, "The client metadata document is not acceptable.");
        }
    }
}
