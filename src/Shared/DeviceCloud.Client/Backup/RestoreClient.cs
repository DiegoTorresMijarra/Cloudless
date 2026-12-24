using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using DeviceCloud.Client.Http;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client;

/// <summary>Device restore (protocolo-backup.md 8.3). Error responses are <see cref="ProtocolException"/>.</summary>
public interface IRestoreClient
{
    Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct);

    /// <summary>Every item of the listing, following the cursor.</summary>
    IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request, CancellationToken ct);

    Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct);

    /// <summary>As above, also for a File in the trash when <paramref name="includeTrash"/>.</summary>
    Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct);

    /// <summary>
    /// The content of a Version from <paramref name="offset"/>; the caller disposes the stream. A resumption whose <c>ETag</c> differs
    /// from the one seen before, or that the server does not answer from that offset, throws <see cref="InvalidDataException"/>.
    /// </summary>
    Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct);
}

public sealed class RestoreClient(DeviceCloudChannel channel) : IRestoreClient
{
    private const string Restore = "api/backup/device/restore/";

    private readonly HttpClient _http = channel.Http;

    // The ETag of each Version downloaded by this client, to recognise another content when resuming.
    private readonly ConcurrentDictionary<Guid, string> _etags = new();

    public async Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct) =>
        (await _http.GetAsync<RestoreRootsResponse>(Restore + "roots", ct).ConfigureAwait(false)).Roots;

    public async IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        do
        {
            var page = await _http.PostAsync<RestoreListingResponse>(Restore + "listing", request, ct).ConfigureAwait(false);
            foreach (var item in page.Items)
                yield return item;
            request = request with { Cursor = page.NextCursor };
        }
        while (request.Cursor is not null);
    }

    public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct) =>
        ListVersionsAsync(fileNodeId, includeTrash: false, ct);

    public async Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct)
    {
        var path = $"{Restore}files/{fileNodeId}/versions{(includeTrash ? "?includeTrash=true" : "")}";
        return (await _http.GetAsync<RestoreVersionsResponse>(path, ct).ConfigureAwait(false)).Versions;
    }

    public async Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Restore}content/{versionId}");
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            if (offset > 0 && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != offset))
                throw new InvalidDataException("The server did not resume the content from the requested offset.");
            if (response.ETag() is { } etag && _etags.GetOrAdd(versionId, etag) != etag && offset > 0)
                throw new InvalidDataException("The content changed since the download started.");
            if (offset == 0 && response.ETag() is { } started)
                _etags[versionId] = started;

            // Disposing the stream releases the connection.
            return await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}

public interface IAgentReleaseClient
{
    Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct);
}

public sealed class AgentReleaseClient(DeviceCloudChannel channel) : IAgentReleaseClient
{
    private readonly HttpClient _http = channel.Http;

    public Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct) => _http.GetAsync<AgentReleaseCatalog>("api/agent-releases", ct);
}
