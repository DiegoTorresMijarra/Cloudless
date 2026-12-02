using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>A page of a keyset listing; <see cref="NextCursor"/> is null on the last page.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>Filter of <see cref="ISpaceRepository.ListAsync"/>: by owner, state and whether the owner is inactive.</summary>
public sealed record SpaceQuery(UserId? Owner = null, SpaceState? State = null, bool? OwnerInactive = null);

/// <summary>One active child in a listing (section 3.1). The cursor is the <c>NormalizedName</c> of the last item.</summary>
public sealed record NodeListItem(NodeId Id, NodeKind Kind, NodeName Name, DeviceId? DeviceId, DateTimeOffset UpdatedAt);

/// <summary>Active children of a Folder or DeviceRoot, ordered ordinally by <c>NormalizedName</c>.</summary>
public sealed record ChildrenQuery(int PageSize, string? Cursor = null);

/// <summary>An ancestor of a Node. <see cref="Depth"/> is 0 for the Node itself, 1 for its parent, and so on.</summary>
public sealed record NodeAncestor(Node Node, int Depth);

/// <summary>How <see cref="INodeRepository.LockNodesInOrderAsync"/> locks a row (section 6.4).</summary>
public enum NodeLockMode
{
    /// <summary><c>FOR SHARE</c>: the parent of something that is being inserted.</summary>
    Share,

    /// <summary><c>FOR NO KEY UPDATE</c>: exclusive, but compatible with the implicit <c>FOR KEY SHARE</c> of foreign keys (N1).</summary>
    Update,
}

public readonly record struct NodeLockRequest(NodeId Id, NodeLockMode Mode);

/// <summary>A trash root of <see cref="INodeRepository.ListTrashAsync"/>. Keyset order: <c>TrashedAt</c> descending, then <c>Id</c> descending.</summary>
public sealed record TrashEntry(NodeId Id, NodeKind Kind, NodeName Name, NodeId? ParentId, DateTimeOffset TrashedAt, PrincipalRef? TrashedBy);

public sealed record TrashQuery(int PageSize, string? Cursor = null);

/// <summary>
/// A Version removed by a purge batch, so the use case can release references and quota (only what the batch really deleted, N5). The File's name, its
/// ancestors (parent first, up to the root of the Space) and whether it was the current Version are read before the batch deletes the closure:
/// they are what <c>FileVersionPurged</c> needs and they cannot be read afterwards.
/// </summary>
public sealed record PurgedVersion(FileVersionId Id, NodeId NodeId, BlobHash BlobHash, long Size, UserId UploadedByUserId,
    string NodeName, IReadOnlyList<Guid> AncestorIds, bool WasCurrent);

/// <summary>Bytes released from one usage counter.</summary>
public readonly record struct UsageRelease(UsageScope Scope, long Bytes);

/// <summary>
/// Result of one batch of <see cref="INodeRepository.PurgeTrashedSubtreeAsync"/>. <c>RootGone</c> is true when the root no longer exists (this batch deleted it, or
/// someone else did); a batch with no rows and the root still there means another purge took them first, and the caller asks for the next one.
/// </summary>
public sealed record PurgeResult(SpaceId Space, int NodesDeleted, bool RootDeleted, IReadOnlyList<PurgedVersion> Versions, IReadOnlyList<NodeId> NodeIds, bool RootGone = false)
{
    /// <summary>The Nodes this batch really deleted (<c>NodePurged</c>).</summary>
    public IReadOnlyList<NodeId> DeletedNodes => NodeIds;

    /// <summary>The bytes the batch released, per counter (the Space and each uploading user).</summary>
    public IReadOnlyList<UsageRelease> Released()
    {
        var list = new List<UsageRelease>();
        var total = Versions.Sum(v => v.Size);
        if (total > 0) list.Add(new UsageRelease(UsageScope.ForSpace(Space), total));
        list.AddRange(Versions.GroupBy(v => v.UploadedByUserId).OrderBy(g => g.Key.Value)
            .Select(g => new UsageRelease(UsageScope.ForUser(g.Key), g.Sum(v => v.Size))));
        return list;
    }
}

/// <summary>Shape of the subtree of a Node, for validating a move: its height (depth of the deepest descendant below it, 0 for a leaf) and whether a <c>DeviceRoot</c> lives below it.</summary>
public sealed record SubtreeStats(int Height, bool HasDeviceRoot);

/// <summary>What a trash listing shows of a trash root besides its row: the names between the root of the Space and it, and the bytes of every Version below it (nested trash roots included).</summary>
public sealed record TrashEntryDetails(IReadOnlyList<string> ParentNames, long SizeBytes);
