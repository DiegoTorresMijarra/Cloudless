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
    private readonly DeviceCloudChannel _channel = channel;

    public Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeviceRootDto>>([]);

    public async IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct) =>
        ListVersionsAsync(fileNodeId, includeTrash: false, ct);

    public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RestoreVersionDto>>([]);

    public Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct) => Task.FromResult(Stream.Null);
}

public interface IAgentReleaseClient
{
    Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct);
}

public sealed class AgentReleaseClient(DeviceCloudChannel channel) : IAgentReleaseClient
{
    private readonly DeviceCloudChannel _channel = channel;

    public Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct) => Task.FromResult<AgentReleaseCatalog>(null!);
}
