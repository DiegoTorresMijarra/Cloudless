using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>A Node found by name (storage.md 12.3).</summary>
public sealed record NodeSearchHit(NodeId Id, NodeKind Kind, NodeName Name, NodeId? ParentId);

/// <summary>An ancestor of a result inside the searched subtree. <see cref="Depth"/> is 1 for the parent.</summary>
public sealed record SearchAncestor(Guid NodeId, Guid AncestorId, string Name, int Depth);

/// <summary>Search by name among the active descendants of a Node (storage.md 12.3).</summary>
public interface INodeSearch
{
    /// <summary>
    /// Active descendants of <paramref name="rootId"/> (the root excluded) whose <c>NormalizedName</c> matches the pattern, ordered by
    /// <c>(NormalizedName, Id)</c>, after <paramref name="position"/> (<see cref="PositionOf"/> of the last one already seen).
    /// </summary>
    Task<Page<NodeSearchHit>> SearchAsync(NodeId rootId, string containsPattern, string? position, int take, CancellationToken ct);

    /// <summary>The ancestors of each Node, from <paramref name="rootId"/> (included) to its parent.</summary>
    Task<IReadOnlyList<SearchAncestor>> AncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);

    static string PositionOf(NodeSearchHit hit) => hit.Id.Value.ToString("N") + hit.Name.NormalizedName;
}
