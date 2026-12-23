using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>Where a restore listing continues: the sort key of the last Node examined (depth, parent, normalized name, id).</summary>
public sealed record RestorePosition(int Depth, Guid ParentId, string NormalizedName, Guid Id);

/// <summary>A Node below the listed one, <see cref="Depth"/> levels down.</summary>
public sealed record RestoreCandidate(Node Node, int Depth);

/// <summary>The tree reads of the restore (storage.md 13.2).</summary>
public interface IRestoreTreeReads
{
    /// <summary>
    /// Up to <paramref name="take"/> Nodes below <paramref name="rootId"/> (not the Node itself), at most <paramref name="maxDepth"/> levels down,
    /// ordered by (depth, parent, normalized name, id) after <paramref name="after"/>. Without <paramref name="includeTrash"/>, only active ones.
    /// </summary>
    Task<IReadOnlyList<RestoreCandidate>> ListSubtreeAsync(NodeId rootId, int maxDepth, bool includeTrash, RestorePosition? after, int take,
        CancellationToken ct);

    /// <summary>The Nodes of the subtree of <paramref name="rootId"/> that are a strict ancestor of one of <paramref name="nodeIds"/>.</summary>
    Task<IReadOnlyList<Node>> ListAncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<NodeId> nodeIds, CancellationToken ct);

    /// <summary>The children of <paramref name="parentId"/> with that normalized name, the active one first and then the last trashed.</summary>
    Task<IReadOnlyList<Node>> FindChildrenAsync(NodeId parentId, string normalizedName, bool includeTrash, CancellationToken ct);

    /// <summary>Every Version of each of those Files.</summary>
    Task<IReadOnlyList<FileVersion>> ListVersionsManyAsync(IReadOnlyCollection<NodeId> fileIds, CancellationToken ct);
}
