using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>Skeleton of 0103 (the queries come with the implementation).</summary>
internal sealed class IngestionReads(StorageDbContext db) : IIngestionReads
{
    public Task<IReadOnlyList<PathMatch?>> ResolveActivePathsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PathMatch?>>(normalizedPaths.Select(_ => (PathMatch?)null).ToList());

    public Task<bool> HasVersionUploadedByAsync(BlobHash hash, UserId user, CancellationToken ct) => Task.FromResult(false);

    public Task<long> CountActiveFilesUnderAsync(NodeId node, CancellationToken ct) => Task.FromResult(db is null ? -1L : 0L);
}
