namespace DeviceCloud.Storage.Contracts;

/// <summary>Audit actions of the Storage module (docs/modules/storage.md 7.2). Use these constants, never literals. Each issue adds its own.</summary>
public static class StorageAuditActions
{
    public const string SuperadminAccess = "storage.superadmin.access";
    public const string AccessDenied = "storage.access.denied";
    public const string SpaceCreated = "storage.space.created";
    public const string SpaceUpdated = "storage.space.updated";
    public const string SpaceOwnerChanged = "storage.space.owner_changed";
    public const string SpaceDeleted = "storage.space.deleted";
    public const string SpaceDeletionCompleted = "storage.space.deletion_completed";
    public const string QuotaChanged = "storage.quota.changed";
    public const string QuotaExceeded = "storage.quota.exceeded";
    public const string QuotaWarningFailed = "storage.quota.warning_failed";
    public const string QuotaReservationsExpired = "storage.quota.reservations_expired";
    public const string UsageDriftCorrected = "storage.usage.drift_corrected";
    public const string UsageRecomputeFailed = "storage.usage.recompute_failed";
    public const string PersonalSpaceCreated = "storage.personal_space.created";
    public const string SpaceOwnerInactive = "storage.space.owner_inactive";
    public const string UserSpacesReassigned = "storage.user.spaces_reassigned";
    public const string NodeCreated = "storage.node.created";
    public const string ZipPrepared = "storage.zip.prepared";
    public const string VersionCreated = "storage.version.created";
    public const string VersionRestored = "storage.version.restored";
    public const string VersionDeleted = "storage.version.deleted";
    public const string DeviceRootCreated = "storage.device_root.created";
    public const string NodeMoved = "storage.node.moved";

    /// <summary>The other half of a move between Spaces, recorded in the destination Space (storage.md 12.1).</summary>
    public const string NodeMovedIn = "storage.node.moved_in";
    public const string NodeRenamed = "storage.node.renamed";
    public const string NodeTrashed = "storage.node.trashed";
    public const string NodeRestored = "storage.node.restored";
    public const string NodePurged = "storage.node.purged";
    public const string TrashEmptied = "storage.trash.emptied";
    public const string TrashExpired = "storage.trash.expired";
    public const string SpaceVersioningChanged = "storage.space.versioning_changed";
    public const string VersioningOverrideSet = "storage.versioning_override.set";
    public const string VersioningOverrideRemoved = "storage.versioning_override.removed";
    public const string GcBlobMissing = "storage.gc.blob_missing";
    public const string RetentionApplied = "storage.retention.applied";
    public const string MaintenanceTriggered = "storage.maintenance.triggered";
    public const string GcCompleted = "storage.gc.completed";
}

/// <summary>Stable error codes of the authorization of Storage (storage.md 5.1).</summary>
public static class StorageAuthorizationErrorCodes
{
    public const string NodeActionDenied = "node_action_denied";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
    public const string SpaceNotManageable = "space_not_manageable";
    public const string UserNotManageable = "user_not_manageable";
}
