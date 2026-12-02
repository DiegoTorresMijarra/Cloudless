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
    public NodeName Name { get; private set; }
    public SpaceKind Kind { get; private set; }
    public UserId OwnerUserId { get; private set; }

    /// <summary>Null in personal Spaces (the system creates them).</summary>
    public UserId? CreatedByUserId { get; }

    public NodeId RootNodeId { get; }

    /// <summary>Null means no limit.</summary>
    public long? QuotaBytes { get; private set; }

    public int TrashDays { get; private set; }

    /// <summary>Policy of the Space; a Folder can override it (section 2.5).</summary>
    public VersioningPolicy Versioning { get; private set; }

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

    public void Rename(NodeName name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = now;
    }

    public void SetTrashDays(int trashDays, DateTimeOffset now)
    {
        if (trashDays is < MinTrashDays or > MaxTrashDays)
            throw new StorageDomainException(StorageErrorCodes.InvalidTrashDays, $"TrashDays is between {MinTrashDays} and {MaxTrashDays}.");
        TrashDays = trashDays;
        UpdatedAt = now;
    }

    /// <summary>Replaces the whole policy of the Space (storage.md 2.5); the caller already asked for confirmation if it keeps less history.</summary>
    public void SetVersioning(VersioningPolicy policy, DateTimeOffset now)
    {
        Versioning = policy;
        UpdatedAt = now;
    }

    public void SetQuota(long? quotaBytes, DateTimeOffset now)
    {
        if (quotaBytes is < 0)
            throw new StorageDomainException(StorageErrorCodes.InvalidQuota, "A quota is zero or more bytes, or null for no limit.");
        QuotaBytes = quotaBytes;
        UpdatedAt = now;
    }

    /// <summary>Marks the Space as owned by a deactivated user (storage.md 6.11). Returns false if it already was (idempotent, the first date stays).</summary>
    public bool MarkOwnerInactive(DateTimeOffset now)
    {
        if (OwnerInactiveSince is not null)
            return false;
        OwnerInactiveSince = now;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Clears the mark of <see cref="MarkOwnerInactive"/>. Returns false if there was none.</summary>
    public bool ClearOwnerInactive(DateTimeOffset now)
    {
        if (OwnerInactiveSince is null)
            return false;
        OwnerInactiveSince = null;
        UpdatedAt = now;
        return true;
    }

    /// <summary>The owner of a personal Space is fixed (storage.md 2.1).</summary>
    public void ChangeOwner(UserId newOwner, DateTimeOffset now)
    {
        if (Kind == SpaceKind.Personal)
            throw new StorageDomainException(StorageErrorCodes.PersonalSpaceOwnerFixed, "The owner of a personal Space cannot change.");
        OwnerUserId = newOwner;
        OwnerInactiveSince = null;
        UpdatedAt = now;
    }

    /// <summary>
    /// Hands the Space to another user when its owner is deactivated (storage.md 6.11). A personal Space becomes shared (name and content stay);
    /// the mark of an inactive owner is cleared. Unlike <see cref="ChangeOwner"/>, it accepts a personal Space. A Space being deleted
    /// is refused (<c>space_deleting</c>); handing a Space to its current owner changes nothing.
    /// </summary>
    public void ReassignFromDeactivatedOwner(UserId newOwner, DateTimeOffset now)
    {
        if (State != SpaceState.Active)
            throw new StorageDomainException(StorageErrorCodes.SpaceDeleting, "The Space is being deleted.");
        if (newOwner == OwnerUserId)
            return;
        Kind = SpaceKind.Shared;
        OwnerUserId = newOwner;
        OwnerInactiveSince = null;
        UpdatedAt = now;
    }

    /// <summary>
    /// Starts the deletion of the Space (storage.md 6.12): from now on it rejects every operation but the query (<c>space_deleting</c>) and does not appear
    /// in listings. It is final: only the background purge ends it, by removing the Space. A Space that is already being deleted is refused.
    /// </summary>
    public void BeginDeletion(DateTimeOffset now)
    {
        if (State == SpaceState.Deleting)
            throw new StorageDomainException(StorageErrorCodes.SpaceDeleting, "The Space is being deleted.");
        State = SpaceState.Deleting;
        UpdatedAt = now;
    }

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
