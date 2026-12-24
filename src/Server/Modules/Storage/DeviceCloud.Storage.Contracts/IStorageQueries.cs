namespace DeviceCloud.Storage.Contracts;

/// <summary>Kind of a Node as other modules see it. Same values as the domain enum, which Contracts cannot reference.</summary>
public enum StorageNodeKind { Folder = 0, File = 1, DeviceRoot = 2 }

/// <summary>State of a Node as other modules see it (<c>Trashed</c> while it is in the trash).</summary>
public enum StorageNodeState { Active = 0, Trashed = 1 }

/// <summary>Where a Node lives (storage.md 3.3): its Space, the current owner of that Space, its kind, its Device (a DeviceRoot) and its state.</summary>
public sealed record NodeLocation(Guid SpaceId, Guid OwnerUserId, StorageNodeKind Kind, Guid? DeviceId, StorageNodeState State);

/// <summary>A Space owned by a user with its usage (storage.md 9.3). <c>Kind</c> is <c>personal</c> or <c>shared</c>.</summary>
public sealed record SpaceStorageSummary(Guid Id, string Name, string Kind, long UsedBytes, long? QuotaBytes, long ReservedBytes = 0);

/// <summary>What a user uploaded (<see cref="UsedBytes"/>, in every Space), their quota (null: no limit) and the Spaces they own.</summary>
public sealed record UserStorageSummary(Guid UserId, long UsedBytes, long? QuotaBytes, IReadOnlyList<SpaceStorageSummary> Spaces, long ReservedBytes = 0);

/// <summary>State of a Space as other modules see it.</summary>
public enum StorageSpaceState { Active = 0, Deleting = 1 }

/// <summary>A Space seen from other modules: its current owner, name, root Node and state.</summary>
public sealed record StorageSpaceSummary(Guid SpaceId, Guid OwnerUserId, string Name, Guid RootNodeId, StorageSpaceState State);

/// <summary>
/// An <c>Active</c> quota reservation with the name of its Space (storage.md 12.8, issue 0149). <c>HolderKind</c> says who holds it
/// (<c>BackupRun</c>) and <c>HolderId</c> which one.
/// </summary>
public sealed record ActiveQuotaReservationDetail(
    Guid ReservationId, string HolderKind, Guid HolderId, Guid SpaceId, string SpaceName, Guid UserId, long ReservedBytes, long RemainingBytes, DateTimeOffset ExpiresAt);

/// <summary>
/// Read-only facade of the tree that other modules inject (storage.md 3.3, issue 0049). It is not reachable over HTTP, so it checks no
/// permission: the caller is a module, not a principal. The E3 additions arrive with their issues.
/// </summary>
public interface IStorageQueries
{
    /// <summary>Null if the Node does not exist.</summary>
    Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct);

    /// <summary>The Node itself first and then its ancestors up to the root of the Space; empty if the Node does not exist.</summary>
    Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct);

    /// <summary>True if the Node is one of <paramref name="roots"/> or hangs below one of them. Roots that do not exist grant nothing.</summary>
    Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct);

    /// <summary>The DeviceRoot Nodes of the Device in every Space (only active ones), by id.</summary>
    Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Usage and quota of the user and of the Spaces they own (the trash counts, storage.md 2.6). A user without activity reads as zero.</summary>
    Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct);

    /// <summary>Ids of the <c>Active</c> Spaces whose current owner is in <paramref name="ownerUserIds"/> (personal ones included). Empty list in, empty list out.</summary>
    Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct);

    /// <summary>Null if the Space does not exist (a Space in <c>Deleting</c> is returned with that state).</summary>
    Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct);

    /// <summary>Names of the Nodes that exist (missing ids are absent from the result). Added by E3 (issue 0084) for the ACL view.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);

    /// <summary>
    /// <see cref="GetAncestorIdsAsync"/> for many Nodes in one query (Node itself first, then up to the root). A Node that does not exist is
    /// absent from the result. Added by E3 (issue 0094).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);

    /// <summary><see cref="GetNodeLocationAsync"/> for many Nodes in one query; missing Nodes are absent. Added by E3 (issue 0094).</summary>
    Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);

    /// <summary>
    /// Ids of <paramref name="rootId"/> and every Node below it, trashed ones included, ordered by Id: the page after <paramref name="cursor"/> (the last
    /// Id of the previous page) of at most <paramref name="limit"/> (issue 0144). Empty when the Node does not exist.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct);

    /// <summary>
    /// The <c>Active</c> quota reservations of the Space and of the user (each filter applies when it is not null; both null: all), with the name
    /// of their Space, in no particular order. Added by E5 (issue 0149).
    /// </summary>
    Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct);

    /// <summary>The File a Version belongs to, or null if there is no such Version. Backup checks the DeviceRoot with it before authorizing.</summary>
    Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct);
}
