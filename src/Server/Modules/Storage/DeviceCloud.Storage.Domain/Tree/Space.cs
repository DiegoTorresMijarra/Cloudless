namespace DeviceCloud.Storage.Domain;

public enum SpaceKind
{
    Personal,
    Shared,
}

public enum SpaceState
{
    Active,
    Deleting,
}

/// <summary>A Space and its tree root (storage.md section 2.1).</summary>
public sealed class Space
{
    public const int DefaultTrashDays = 30;
    public const int MinTrashDays = 1;
    public const int MaxTrashDays = 3650;

    private Space(SpaceId id, NodeName name, SpaceKind kind, UserId ownerUserId, UserId? createdByUserId, NodeId rootNodeId,
        long? quotaBytes, int trashDays, VersioningPolicy versioning, DateTimeOffset now)
    {
        Id = id;
        Name = name;
        Kind = kind;
        OwnerUserId = ownerUserId;
        CreatedByUserId = createdByUserId;
        RootNodeId = rootNodeId;
        QuotaBytes = quotaBytes;
        TrashDays = trashDays;
        Versioning = versioning;
        State = SpaceState.Active;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public SpaceId Id { get; }
    public NodeName Name { get; }
    public SpaceKind Kind { get; }
    public UserId OwnerUserId { get; }

    /// <summary>Null in personal Spaces (the system creates them).</summary>
    public UserId? CreatedByUserId { get; }

    public NodeId RootNodeId { get; }

    /// <summary>Null means no limit.</summary>
    public long? QuotaBytes { get; }

    public int TrashDays { get; }

    /// <summary>Policy of the Space; a Folder can override it (section 2.5).</summary>
    public VersioningPolicy Versioning { get; }

    public SpaceState State { get; private set; }
    public DateTimeOffset? OwnerInactiveSince { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Rebuilds a Space from persisted state (persistence adapter only; it checks no rule).</summary>
    public static Space Rehydrate(SpaceId id, NodeName name, SpaceKind kind, UserId ownerUserId, UserId? createdByUserId, NodeId rootNodeId,
        long? quotaBytes, int trashDays, VersioningPolicy versioning, SpaceState state, DateTimeOffset? ownerInactiveSince,
        DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(id, name, kind, ownerUserId, createdByUserId, rootNodeId, quotaBytes, trashDays, versioning, createdAt)
        {
            State = state,
            OwnerInactiveSince = ownerInactiveSince,
            UpdatedAt = updatedAt,
        };

    /// <summary>Creates a Space together with its root Node (a <c>Folder</c> without parent, named like the Space).</summary>
    public static (Space Space, Node Root) Create(SpaceId id, NodeId rootNodeId, NodeName name, SpaceKind kind, UserId ownerUserId,
        UserId? createdByUserId, long? quotaBytes, int trashDays, DateTimeOffset now, VersioningPolicy? versioning = null)
    {
        if (quotaBytes is < 0)
            throw new StorageDomainException(StorageErrorCodes.InvalidQuota, "A quota is zero or more bytes, or null for no limit.");
        if (trashDays is < MinTrashDays or > MaxTrashDays)
            throw new StorageDomainException(StorageErrorCodes.InvalidTrashDays, $"TrashDays is between {MinTrashDays} and {MaxTrashDays}.");
        var space = new Space(id, name, kind, ownerUserId, createdByUserId, rootNodeId, quotaBytes, trashDays,
            versioning ?? VersioningPolicy.Default, now);
        return (space, Node.CreateRoot(rootNodeId, id, name, now));
    }
}
