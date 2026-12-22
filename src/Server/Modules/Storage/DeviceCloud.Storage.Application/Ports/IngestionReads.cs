using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>An active Node found by a path; <see cref="Current"/> is the current Version of a File (null for a Folder or a DeviceRoot).</summary>
public sealed record PathMatch(NodeId NodeId, NodeKind Kind, FileVersion? Current);

/// <summary>
/// Reads of the ingestion facade (0103, storage.md 3.3). None takes a lock: they are hints that the caller checks again under the locks of
/// storage.md 6.4 before it changes anything. A port apart from <see cref="INodeRepository"/> so that the lock protocol keeps one place.
/// </summary>
public interface IIngestionReads
{
    /// <summary>
    /// The active Node at each path below the base, in the order of <paramref name="normalizedPaths"/> (each a list of normalized names), or null
    /// where there is none. One query for all the paths, with the current Version of each File.
    /// </summary>
    Task<IReadOnlyList<PathMatch?>> ResolveActivePathsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct);

    /// <summary>
    /// Like <see cref="ResolveActivePathsAsync"/> but with every level that exists: per path, the Nodes of its first segments, in order.
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<PathMatch>>> ResolveActivePathChainsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct);

    /// <summary>Whether the user uploaded some Version (current, previous or of a File in the trash) with that hash.</summary>
    Task<bool> HasVersionUploadedByAsync(BlobHash hash, UserId user, CancellationToken ct);

    /// <summary>The active Files below the Node (any depth, the Node excluded); 0 if it does not exist.</summary>
    Task<long> CountActiveFilesUnderAsync(NodeId node, CancellationToken ct);
}
