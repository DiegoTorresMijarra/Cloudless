namespace DeviceCloud.Settings.Contracts;

/// <summary>Error codes of the Settings API (settings.md 6 and 9).</summary>
public static class SettingsErrorCodes
{
    public const string NotFound = "setting_not_found";
    public const string InvalidValue = "invalid_setting_value";
    public const string VersionMismatch = "setting_version_mismatch";
    public const string VersionRequired = "setting_version_required";
    public const string SuperadminRequired = "superadmin_required";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
    public const string InteractiveSessionRequired = "interactive_session_required";
}

/// <summary>Audit actions of the Settings module (settings.md 8).</summary>
public static class SettingsAuditActions
{
    public const string Changed = "settings.changed";
    public const string Reset = "settings.reset";
    public const string AccessDenied = "settings.access.denied";
}
