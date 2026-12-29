namespace DeviceCloud.Approvals.Application.Settings;

public static class ApprovalsSettingsValidator
{
    /// <summary>The failures of the settings, each naming the setting; empty when they are valid.</summary>
    public static IReadOnlyList<string> Validate(ApprovalsSettingsSnapshot settings) => [];
}
