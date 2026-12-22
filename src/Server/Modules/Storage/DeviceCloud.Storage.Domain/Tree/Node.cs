namespace DeviceCloud.Storage.Domain;

public enum NodeKind
{
    Folder,
    File,
    DeviceRoot,
}

public enum NodeState
{
    Active,
    Trashed,
}

/// <summary>
/// A Node of a Space's tree (storage.md section 2.1). Rules of sections 2.2 and 2.3 live here and in <see cref="TreePolicy"/>;
/// the tree context (target, ancestors) is passed in by the caller, so the domain never reads persistence.
/// Moving and renaming only change metadata: they never touch Versions or Blobs.
/// </summary>
public sealed class Node
{
    private Node(NodeId id, SpaceId spaceId, NodeId? parentId, NodeKind kind, NodeName name, DeviceId? deviceId, DateTimeOffset now)
    {
        Id = id;
        SpaceId = spaceId;
        ParentId = parentId;
        Kind = kind;
        Name = name;
        DeviceId = deviceId;
        State = NodeState.Active;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public NodeId Id { get; }
    public SpaceId SpaceId { get; private set; }
    public NodeId? ParentId { get; private set; }
    public NodeKind Kind { get; }
    public NodeName Name { get; private set; }
    public DeviceId? DeviceId { get; }
    public NodeState State { get; private set; }
    public DateTimeOffset? TrashedAt { get; private set; }
    public PrincipalRef? TrashedBy { get; private set; }

    /// <summary>The Node the principal sent to the trash; the Node itself when it is the trash root.</summary>
    public NodeId? TrashRootId { get; private set; }

    /// <summary>Set on trash roots whose purge has started: they can no longer be restored (storage.md section 6.4).</summary>
    public DateTimeOffset? PurgeStartedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The root Node of a Space: a <c>Folder</c> without a parent.</summary>
    public bool IsRoot => ParentId is null;

    public bool IsTrashed => State == NodeState.Trashed;

    /// <summary>
    /// Rebuilds a Node from persisted state. Only the persistence adapter calls it: it checks no rule, because the stored
    /// state was valid when it was written.
    /// </summary>
    public static Node Rehydrate(NodeId id, SpaceId spaceId, NodeId? parentId, NodeKind kind, NodeName name, DeviceId? deviceId,
        NodeState state, DateTimeOffset? trashedAt, PrincipalRef? trashedBy, NodeId? trashRootId, DateTimeOffset? purgeStartedAt,
        DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(id, spaceId, parentId, kind, name, deviceId, createdAt)
        {
            State = state,
            TrashedAt = trashedAt,
            TrashedBy = trashedBy,
            TrashRootId = trashRootId,
            PurgeStartedAt = purgeStartedAt,
            UpdatedAt = updatedAt,
        };

    public static Node CreateRoot(NodeId id, SpaceId spaceId, NodeName name, DateTimeOffset now) =>
        new(id, spaceId, null, NodeKind.Folder, name, null, now);

    /// <summary>Creates a child of <paramref name="parent"/>. <paramref name="parentAncestors"/> goes from the parent's parent up to the root.</summary>
    public static Node CreateChild(NodeId id, NodeKind kind, NodeName name, Node parent, IReadOnlyList<Node> parentAncestors,
        int maxDepth, DeviceId? deviceId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if ((kind == NodeKind.DeviceRoot) != deviceId.HasValue)
            throw new ArgumentException("A DeviceRoot has a DeviceId and no other kind does.", nameof(deviceId));
        TreePolicy.ValidateCreate(kind, parent, parentAncestors, maxDepth);
        return new Node(id, parent.SpaceId, parent.Id, kind, name, deviceId, now);
    }

    public void Rename(NodeName newName, DateTimeOffset now)
    {
        TreePolicy.ValidateRename(this);
        Name = newName;
        UpdatedAt = now;
    }

    /// <summary>Moves under <paramref name="target"/> (see <see cref="TreePolicy.ValidateMove"/>).</summary>
    public void MoveTo(Node target, IReadOnlyList<Node> targetAncestors, int maxDepth, DateTimeOffset now,
        int subtreeHeight = 0, bool subtreeHasDeviceRoot = false, IReadOnlyList<Node>? sourceAncestors = null)
    {
        TreePolicy.ValidateMove(this, target, targetAncestors, maxDepth, subtreeHeight, subtreeHasDeviceRoot, sourceAncestors);
        ParentId = target.Id;
        SpaceId = target.SpaceId;
        UpdatedAt = now;
    }

    /// <summary>Marks the Node as trashed. <paramref name="trashRootId"/> is the Node the principal deleted (this one, or an ancestor).</summary>
    public void Trash(PrincipalRef by, NodeId trashRootId, DateTimeOffset now)
    {
        TreePolicy.ValidateTrash(this);
        State = NodeState.Trashed;
        TrashedAt = now;
        TrashedBy = by;
        TrashRootId = trashRootId;
        UpdatedAt = now;
    }

    public void Restore(DateTimeOffset now)
    {
        if (!IsTrashed) throw new StorageDomainException(StorageErrorCodes.NotInTrash);
        State = NodeState.Active;
        TrashedAt = null;
        TrashedBy = null;
        TrashRootId = null;
        UpdatedAt = now;
    }

    /// <summary>A trashed Node admits no new Versions (section 2.2).</summary>
    public void EnsureAcceptsVersions()
    {
        if (IsTrashed) throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        if (Kind != NodeKind.File) throw new StorageDomainException(StorageErrorCodes.ParentNotFolder, "Only a File has Versions.");
    }
}
