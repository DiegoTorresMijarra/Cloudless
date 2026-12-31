using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>Persistence of Spaces (storage.md section 3.1). Name and personal-Space uniqueness is enforced by the database.</summary>
public interface ISpaceRepository
{
    Task<Space?> GetAsync(SpaceId id, CancellationToken ct);
    Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct);

    /// <summary>
    /// Reads the row again with <c>FOR NO KEY UPDATE</c> (level 2 of storage.md 6.4) and returns its current values, even if this scope had read the
    /// Space before: the tracked copy is replaced, so a later <see cref="UpdateAsync"/> checks the version read under the lock. Needs an open
    /// transaction. Null if it does not exist.
    /// </summary>
    Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct);

    /// <summary>
    /// The state of the Space read with <c>FOR SHARE</c> (level 2 of storage.md 6.4): the transition to <c>Deleting</c> waits for whoever holds it. Null if the
    /// Space does not exist. Needs an open transaction.
    /// </summary>
    Task<SpaceState?> LockStateSharedAsync(SpaceId id, CancellationToken ct);

    /// <summary>Whether a Space with this normalized name exists (<see cref="NodeName.NormalizedName"/>).</summary>
    Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct);

    Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct);

    /// <summary>Space, root Node and <c>NodeClosure (root, root, 0)</c> in one transaction. Fails with <c>space_name_taken</c>.</summary>
    Task AddAsync(Space space, Node root, CancellationToken ct);

    /// <summary>Also renames the root Node when the name changed (same transaction). Optimistic concurrency on <c>RowVersion</c>: fails with <see cref="StorageConcurrencyException"/> if another writer got there first.</summary>
    Task UpdateAsync(Space space, CancellationToken ct);

    /// <summary>Only after purging its content.</summary>
    Task RemoveAsync(SpaceId id, CancellationToken ct);
}

/// <summary>
/// Persistence of the tree (storage.md section 3.1). The lock methods need an open transaction (<see cref="IStorageUnitOfWork"/>)
/// and follow the global order of section 6.4.
/// </summary>
public interface INodeRepository
{
    Task<Node?> GetAsync(NodeId id, CancellationToken ct);

    /// <summary>The active child with this normalized name (<see cref="NodeName.NormalizedName"/>), if any.</summary>
    Task<Node?> FindActiveChildAsync(NodeId parentId, string normalizedName, CancellationToken ct);

    /// <summary>Which of those normalized names an active child of the parent already has, in one query and without locks.</summary>
    Task<IReadOnlySet<string>> FindActiveChildNamesAsync(NodeId parentId, IReadOnlyCollection<string> normalizedNames, CancellationToken ct);

    Task<Page<NodeListItem>> ListChildrenAsync(NodeId parentId, ChildrenQuery query, CancellationToken ct);

    /// <summary>The Node itself (depth 0) and its ancestors up to the root, by ascending depth.</summary>
    Task<IReadOnlyList<NodeAncestor>> GetAncestorsAsync(NodeId id, CancellationToken ct);

    /// <summary>Height of the subtree below the Node and whether it contains a <c>DeviceRoot</c> (the Node itself excluded), by <c>NodeClosure</c>.</summary>
    Task<SubtreeStats> GetSubtreeStatsAsync(NodeId root, CancellationToken ct);

    Task<bool> IsInSubtreeAsync(NodeId node, IReadOnlyCollection<NodeId> roots, CancellationToken ct);

    /// <summary>Inserts the Node and its <c>NodeClosure</c> (the parent's ancestors plus <c>(n, n, 0)</c>). Fails with <c>name_conflict</c> or <c>device_root_conflict</c>.</summary>
    Task AddAsync(Node node, CancellationToken ct);

    /// <summary>The Nodes of the subtree of <paramref name="root"/> (itself and the trashed ones included), counting no further than <paramref name="limit"/>.</summary>
    Task<int> CountSubtreeAsync(NodeId root, int limit, CancellationToken ct);

    /// <summary>The Node and everything below it, the trashed ones included, up to <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<NodeId>> ListSubtreeIdsAsync(NodeId root, int limit, CancellationToken ct);

    /// <summary>What a move of the subtree of <paramref name="root"/> (itself and the trashed Nodes included) to another Space takes with it, in one set query.</summary>
    Task<SubtreeTransfer> GetSubtreeTransferAsync(NodeId root, CancellationToken ct);

    /// <summary>Changes <c>ParentId</c> and name, and rewrites the closure of the subtree. Fails with <c>invalid_move</c> if the target is inside the subtree, and with <c>name_conflict</c>.</summary>
    Task MoveAsync(NodeId id, NodeId newParentId, NodeName name, CancellationToken ct);

    Task RenameAsync(NodeId id, NodeName name, CancellationToken ct);

    /// <summary>Advisory lock of the Space until the end of the transaction: move, trash, restore and purge.</summary>
    Task LockTreeAsync(SpaceId space, CancellationToken ct);

    /// <summary><c>FOR SHARE</c> on the parent and, under the lock, a check that it is still <c>Active</c> (<c>node_in_trash</c> otherwise). Null if it does not exist.</summary>
    Task<Node?> LockParentForInsertAsync(NodeId parentId, CancellationToken ct);

    /// <summary>One row, exclusive (<c>FOR NO KEY UPDATE</c>, see <see cref="NodeLockMode.Update"/>). Null if it does not exist.</summary>
    Task<Node?> LockForUpdateAsync(NodeId id, CancellationToken ct);

    /// <summary>Every row of the subtree, exclusive, in ascending <c>Id</c> order.</summary>
    Task LockSubtreeForUpdateAsync(NodeId root, CancellationToken ct);

    /// <summary>Several Nodes in ascending <c>Id</c> order, each with its mode: the global order of section 6.4. Missing Nodes are skipped.</summary>
    Task<IReadOnlyList<Node>> LockNodesInOrderAsync(IReadOnlyList<NodeLockRequest> requests, CancellationToken ct);

    /// <summary>Marks the active Nodes of the subtree as <c>Trashed</c> with one statement that rereads the closure (after the locks). Returns how many changed.</summary>
    Task<int> TrashSubtreeAsync(NodeId root, PrincipalRef by, DateTimeOffset at, CancellationToken ct);

    /// <summary>Restores the root (under <paramref name="parentId"/> with <paramref name="name"/>) and the Nodes with its <c>TrashRootId</c>. Returns how many changed.</summary>
    Task<int> RestoreSubtreeAsync(NodeId trashRoot, NodeId parentId, NodeName name, CancellationToken ct);

    Task<Page<TrashEntry>> ListTrashAsync(SpaceId space, TrashQuery query, CancellationToken ct);

    /// <summary>
    /// Original path (names of the ancestors below the root of the Space, from the top) and size (sum of the Versions of the whole subtree) of
    /// several trash roots, in three statements whatever their number. A root that does not exist is missing from the result. The size of a root
    /// includes the nested trash roots below it, which also appear as entries of their own.
    /// </summary>
    Task<IReadOnlyDictionary<NodeId, TrashEntryDetails>> DescribeTrashRootsAsync(IReadOnlyCollection<NodeId> roots, CancellationToken ct);

    /// <summary>Trash roots whose time has passed (<c>TrashedAt + TrashDays &lt; now</c>) or whose purge already started.</summary>
    Task<IReadOnlyList<NodeId>> ListExpiredTrashRootsAsync(DateTimeOffset now, int batch, CancellationToken ct);

    /// <summary>
    /// Deletes one batch of the subtree of a trash root, leaves first, with its Versions. The first batch locks the whole subtree and
    /// sets <c>PurgeStartedAt</c> (to the current time of the <see cref="TimeProvider"/>); later batches lock only the root and the rows of the batch (section 6.4).
    /// </summary>
    Task<PurgeResult> PurgeTrashedSubtreeAsync(NodeId trashRoot, int batch, CancellationToken ct);

    Task<Node?> FindDeviceRootAsync(SpaceId space, DeviceId device, CancellationToken ct);
    Task<IReadOnlyList<NodeId>> ListDeviceRootIdsAsync(DeviceId device, CancellationToken ct);
}

public interface IStorageReadSnapshot
{
    /// <summary>
    /// Runs <paramref name="work"/> in one read-only <c>REPEATABLE READ</c> transaction: everything it reads is of the same instant.
    /// Called inside a running transaction it just runs the work.
    /// </summary>
    Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public interface IStorageUnitOfWork
{
    /// <summary>
    /// One PostgreSQL transaction. On <c>40P01</c> or <c>40001</c> it rolls back and runs <paramref name="work"/> again, up to
    /// <c>TransactionRetry.MaxAttempts</c> times with exponential waits and jitter; then it throws <see cref="StorageBusyException"/>.
    /// <paramref name="work"/> must have no effects outside the transaction. Called inside a running unit of work it just runs the work.
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);

    /// <summary>
    /// Runs <paramref name="work"/> under a savepoint of the open transaction (call it inside <see cref="ExecuteAsync{T}"/>). If it throws, the
    /// transaction goes back to the savepoint (what the work did, locks included, is undone), the change tracker forgets what it held and the
    /// exception goes on. Needed where a violated constraint must not abort the whole transaction (storage.md 6.5, step 3.2).
    /// </summary>
    Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

/// <summary>Nodes of a subtree, the bytes of all their Versions, how many are trashed and whether a trash entry is being purged.</summary>
public sealed record SubtreeTransfer(int Nodes, long Bytes, int TrashedNodes, bool PurgeInProgress);
