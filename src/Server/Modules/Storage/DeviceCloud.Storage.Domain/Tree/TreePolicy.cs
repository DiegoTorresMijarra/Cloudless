namespace DeviceCloud.Storage.Domain;

/// <summary>
/// Pure domain service that validates tree operations (storage.md section 2.2). Ancestor lists are parameters, ordered from the
/// parent of the destination up to the root and excluding the destination itself. The depth of the root Node is 0.
/// </summary>
public static class TreePolicy
{
    /// <summary>Creating a child of <paramref name="parent"/>.</summary>
    public static void ValidateCreate(NodeKind kind, Node parent, IReadOnlyList<Node> parentAncestors, int maxDepth)
    {
        EnsureDestination(parent);
        if (kind == NodeKind.DeviceRoot) EnsureNoDeviceRootAbove(parent, parentAncestors);
        EnsureDepth(parentAncestors.Count + 1, 0, maxDepth);
    }

    /// <summary>
    /// Moving <paramref name="node"/> under <paramref name="target"/>. <paramref name="subtreeHeight"/> is the depth of the deepest
    /// descendant below the node (0 for a leaf) and <paramref name="subtreeHasDeviceRoot"/> tells whether a DeviceRoot lives below it.
    /// </summary>
    public static void ValidateMove(Node node, Node target, IReadOnlyList<Node> targetAncestors, int maxDepth,
        int subtreeHeight = 0, bool subtreeHasDeviceRoot = false, IReadOnlyList<Node>? sourceAncestors = null)
    {
        if (node.IsRoot) throw new StorageDomainException(StorageErrorCodes.RootNodeImmutable);
        if (node.IsTrashed) throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        // Rule 2 of storage.md 12.1: between Spaces, no DeviceRoot takes part on either side.
        if (node.SpaceId != target.SpaceId && (node.Kind == NodeKind.DeviceRoot || subtreeHasDeviceRoot || target.Kind == NodeKind.DeviceRoot
                || targetAncestors.Any(a => a.Kind == NodeKind.DeviceRoot) || sourceAncestors?.Any(a => a.Kind == NodeKind.DeviceRoot) == true))
            throw new StorageDomainException(StorageErrorCodes.DeviceRootCrossSpaceMove);
        EnsureDestination(target);
        if (node.Id == target.Id || targetAncestors.Any(a => a.Id == node.Id))
            throw new StorageDomainException(StorageErrorCodes.InvalidMove, "A Node cannot move into itself or into its own subtree.");
        if (node.Kind == NodeKind.DeviceRoot || subtreeHasDeviceRoot) EnsureNoDeviceRootAbove(target, targetAncestors);
        EnsureDepth(targetAncestors.Count + 1, subtreeHeight, maxDepth);
    }

    /// <summary>Rule 3 of a move between Spaces (storage.md 12.1): an admin assignment does not take data away from its owner.</summary>
    public static void EnsureMoveKeepsOwner(bool decidedByAdminAssignment, UserId? sourceOwner, UserId? targetOwner)
    {
        if (decidedByAdminAssignment && sourceOwner != targetOwner)
            throw new StorageDomainException(StorageErrorCodes.MoveRequiresSuperadmin, "Moving data to another owner needs a superadmin.");
    }

    /// <summary>Trashed Nodes that would expire earlier in the destination (rule 6).</summary>
    public static int TrashedExpiringEarlier(int sourceTrashDays, int targetTrashDays, int trashedNodes) => targetTrashDays < sourceTrashDays ? trashedNodes : 0;

    public static void ValidateRename(Node node)
    {
        if (node.IsRoot) throw new StorageDomainException(StorageErrorCodes.RootNodeImmutable);
        if (node.IsTrashed) throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
    }

    public static void ValidateTrash(Node node)
    {
        if (node.IsRoot) throw new StorageDomainException(StorageErrorCodes.RootNodeImmutable);
        if (node.IsTrashed) throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
    }

    /// <summary>Uniqueness of (parent, NormalizedName) among active Nodes; a trashed Node never blocks a name (<c>name_conflict</c>).</summary>
    public static void EnsureNameAvailable(NodeName name, IEnumerable<Node> siblings, NodeId? except = null)
    {
        if (siblings.Any(s => !s.IsTrashed && s.Id != except && s.Name.NormalizedName == name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.NameConflict);
    }

    private static void EnsureDestination(Node destination)
    {
        if (destination.IsTrashed) throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        if (destination.Kind == NodeKind.File)
            throw new StorageDomainException(StorageErrorCodes.ParentNotFolder, "The destination must be a Folder or a DeviceRoot.");
    }

    private static void EnsureNoDeviceRootAbove(Node destination, IReadOnlyList<Node> ancestors)
    {
        if (destination.Kind == NodeKind.DeviceRoot || ancestors.Any(a => a.Kind == NodeKind.DeviceRoot))
            throw new StorageDomainException(StorageErrorCodes.DeviceRootNesting);
    }

    private static void EnsureDepth(int nodeDepth, int subtreeHeight, int maxDepth)
    {
        if (nodeDepth + subtreeHeight > maxDepth)
            throw new StorageDomainException(StorageErrorCodes.MaxDepthExceeded, $"The tree is at most {maxDepth} levels deep.");
    }
}
