namespace S2.McpServer;

/// <summary>Metadata published by a client at the URL it uses as client_id.</summary>
public sealed record ClientMetadata(string ClientId, string? ClientName, IReadOnlyList<string> RedirectUris);

public sealed class ClientMetadataRejectedException(string reason) : Exception(reason);

public interface IClientMetadataFetcher
{
    Task<ClientMetadata> FetchAsync(Uri url, CancellationToken cancellationToken);
}

public sealed class HttpClientMetadataFetcher : IClientMetadataFetcher
{
    public Task<ClientMetadata> FetchAsync(Uri url, CancellationToken cancellationToken) =>
        throw new NotImplementedException();
}
