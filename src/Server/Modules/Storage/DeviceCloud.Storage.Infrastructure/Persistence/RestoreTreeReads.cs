using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

internal sealed class RestoreTreeReads(StorageDbContext db) : IRestoreTreeReads
{
    public Task<IReadOnlyList<RestoreCandidate>> ListSubtreeAsync(NodeId rootId, int maxDepth, bool includeTrash, RestorePosition? after, int take,
        CancellationToken ct)
    {
        _ = db;
        return Task.FromResult<IReadOnlyList<RestoreCandidate>>([]);
    }

    public Task<IReadOnlyList<Node>> ListAncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<NodeId> nodeIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Node>>([]);

    public Task<IReadOnlyList<Node>> FindChildrenAsync(NodeId parentId, string normalizedName, bool includeTrash, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Node>>([]);

    public Task<IReadOnlyList<FileVersion>> ListVersionsManyAsync(IReadOnlyCollection<NodeId> fileIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FileVersion>>([]);
}
