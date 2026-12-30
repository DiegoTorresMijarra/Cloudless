namespace DeviceCloud.Approvals.Application.Settings;

public sealed record ApprovalsMaintenanceSettings(TimeSpan Interval)
{
    public ApprovalsMaintenanceSettings()
        : this(TimeSpan.FromMinutes(1))
    {
    }
}

/// <summary>The settings of the module with their defaults (approvals.md section 11).</summary>
public sealed record ApprovalsSettingsSnapshot
{
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromHours(1);
    public int MaxPendingPerCredential { get; init; } = 10;
    public int MaxPendingPerUser { get; init; } = 50;
    public TimeSpan ExecutingStaleAfter { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan ExecutionTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public int RetentionDays { get; init; } = 90;
    public ApprovalsMaintenanceSettings Maintenance { get; init; } = new();
}

public interface IApprovalsSettings
{
    ApprovalsSettingsSnapshot Current { get; }
}

/// <summary>The life of a confirmation token (approvals.md section 6.6), from <c>Mcp:Confirmation:Lifetime</c>.</summary>
public interface IConfirmationSettings
{
    TimeSpan Lifetime { get; }
}
