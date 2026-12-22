namespace DeviceCloud.Storage.Domain;

/// <summary>
/// The error codes the Storage domain raises itself (storage.md section 5.2). The domain does not see <c>Storage.Contracts</c>
/// (ADR-0002), so it keeps its own copy of these values.
/// </summary>
public static class StorageErrorCodes
{
    public const string InvalidName = "invalid_name";
    public const string NameConflict = "name_conflict";
    public const string InvalidMove = "invalid_move";
    public const string ParentNotFolder = "parent_not_folder";
    public const string CrossSpaceMoveNotSupported = "cross_space_move_not_supported";
    public const string RootNodeImmutable = "root_node_immutable";
    public const string DeviceRootNesting = "device_root_nesting";
    public const string MaxDepthExceeded = "max_depth_exceeded";
    public const string NodeInTrash = "node_in_trash";
    public const string NotInTrash = "not_in_trash";
    public const string NotATrashRoot = "not_a_trash_root";
    public const string ParentInTrash = "parent_in_trash";
    public const string MoveRequiresSuperadmin = "move_requires_superadmin";
    public const string DeviceRootCrossSpaceMove = "device_root_cross_space_move";
    public const string MoveTooLarge = "move_too_large";
    public const string PurgeInProgress = "purge_in_progress";
    public const string InvalidPolicy = "invalid_policy";
    public const string VersionAlreadyCurrent = "version_already_current";
    public const string VersionNotFound = "version_not_found";
    public const string CannotDeleteCurrentVersion = "cannot_delete_current_version";
    public const string QuotaExceeded = "quota_exceeded";
    public const string InvalidQuota = "invalid_quota";
    public const string InvalidTrashDays = "invalid_trash_days";
    public const string SpaceNameTaken = "space_name_taken";
    public const string DeviceRootConflict = "device_root_conflict";
    public const string PersonalSpaceOwnerFixed = "personal_space_owner_fixed";
    public const string SpaceDeleting = "space_deleting";
}

/// <summary>A violated domain rule, identified by one of <see cref="StorageErrorCodes"/>.</summary>
public class StorageDomainException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}
