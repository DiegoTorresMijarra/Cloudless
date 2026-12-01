namespace DeviceCloud.Storage.Contracts;

/// <summary>Audit actions of the Storage module (docs/modules/storage.md 7.2). Use these constants, never literals. Each issue adds its own.</summary>
public static class StorageAuditActions
{
    public const string SuperadminAccess = "storage.superadmin.access";
    public const string AccessDenied = "storage.access.denied";
}

/// <summary>Stable error codes of the authorization of Storage (storage.md 5.1).</summary>
public static class StorageAuthorizationErrorCodes
{
    public const string NodeActionDenied = "node_action_denied";
    public const string SpaceNotManageable = "space_not_manageable";
    public const string UserNotManageable = "user_not_manageable";
}
