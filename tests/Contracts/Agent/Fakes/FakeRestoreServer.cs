using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

/// <summary>The restore side of the server with a fixed listing; the content can be altered, cut or refused per request.</summary>
public sealed class FakeRestoreServer : IRestoreClient
{
    private readonly Lock _gate = new();
    private int _downloading;

    public List<RestoreEntryDto> Listing { get; } = [];

    public Dictionary<Guid, byte[]> Content { get; } = [];

    public Dictionary<Guid, List<RestoreVersionDto>> Versions { get; } = [];

    public List<RestoreListingRequest> Listings { get; } = [];

    /// <summary>Every download asked for, with its offset.</summary>
    public List<(Guid VersionId, long Offset)> Downloads { get; } = [];

    public int MaxParallelDownloads { get; private set; }

    /// <summary>Replaces the answer of a download; the second argument is the offset. Null answers normally.</summary>
    public Func<Guid, long, Stream?>? OnDownload { get; set; }

    public RestoreEntryDto AddFolder(string relativePath, bool trashed = false)
    {
        var entry = new RestoreEntryDto(Guid.NewGuid(), relativePath, "folder", null, null, null, null, null, trashed, null);
        Listing.Add(entry);
        return entry;
    }

    public RestoreEntryDto AddFile(string relativePath, byte[] content, DateTimeOffset? mtime = null, bool trashed = false)
    {
        var version = Guid.NewGuid();
        Content[version] = content;
        var entry = new RestoreEntryDto(
            Guid.NewGuid(), relativePath, "file", content.Length, Hash(content), mtime, version, 1, trashed, null);
        Listing.Add(entry);
        return entry;
    }

    public static string Hash(byte[] content) => ContentHash.Prefix + Convert.ToHexStringLower(SHA256.HashData(content));

    public static ProtocolException Error(HttpStatusCode status, string code, TimeSpan? retryAfter = null) =>
        new(status, code, retryAfter is not null, retryAfter, null);

    public Task<IReadOnlyList<DeviceRootDto>> ListRootsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeviceRootDto>>([]);

    public async IAsyncEnumerable<RestoreEntryDto> ListAsync(RestoreListingRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        Listings.Add(request);
        await Task.CompletedTask;
        foreach (var entry in Listing.ToList())
            yield return entry;
    }

    public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, CancellationToken ct) =>
        ListVersionsAsync(fileNodeId, includeTrash: false, ct);

    public Task<IReadOnlyList<RestoreVersionDto>> ListVersionsAsync(Guid fileNodeId, bool includeTrash, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RestoreVersionDto>>(Versions.GetValueOrDefault(fileNodeId) ?? []);

    public async Task<Stream> OpenContentAsync(Guid versionId, long offset, CancellationToken ct)
    {
        lock (_gate)
        {
            Downloads.Add((versionId, offset));
            MaxParallelDownloads = Math.Max(MaxParallelDownloads, ++_downloading);
        }

        try
        {
            // Lets other downloads start, so the parallelism can be observed.
            await Task.Yield();
            if (OnDownload?.Invoke(versionId, offset) is { } replaced)
                return replaced;
            if (!Content.TryGetValue(versionId, out var content))
                throw Error(HttpStatusCode.NotFound, "version_not_found");
            return new MemoryStream(content[(int)offset..], writable: false);
        }
        finally
        {
            lock (_gate)
                _downloading--;
        }
    }
}
