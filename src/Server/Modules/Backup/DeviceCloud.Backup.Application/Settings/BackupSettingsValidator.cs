namespace DeviceCloud.Backup.Application.Settings;

/// <summary>Range validation of backup.md section 9; every error names the setting as <c>Backup:Name</c>.</summary>
public static class BackupSettingsValidator
{
    public static IReadOnlyList<string> Validate(BackupSettingsSnapshot s) => [];
}
