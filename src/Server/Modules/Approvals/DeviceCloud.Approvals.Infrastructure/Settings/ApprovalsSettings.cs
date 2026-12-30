using DeviceCloud.Approvals.Application.Settings;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Approvals.Infrastructure.Settings;

public sealed class ApprovalsMaintenanceOptions
{
    public TimeSpan Interval { get; set; } = new ApprovalsMaintenanceSettings().Interval;
}

/// <summary>The bound section <c>Approvals</c>.</summary>
public sealed class ApprovalsOptions
{
    public const string SectionName = "Approvals";

    private static readonly ApprovalsSettingsSnapshot Defaults = new();

    public TimeSpan Lifetime { get; set; } = Defaults.Lifetime;
    public int MaxPendingPerCredential { get; set; } = Defaults.MaxPendingPerCredential;
    public int MaxPendingPerUser { get; set; } = Defaults.MaxPendingPerUser;
    public TimeSpan ExecutingStaleAfter { get; set; } = Defaults.ExecutingStaleAfter;
    public TimeSpan ExecutionTimeout { get; set; } = Defaults.ExecutionTimeout;
    public int RetentionDays { get; set; } = Defaults.RetentionDays;
    public ApprovalsMaintenanceOptions Maintenance { get; set; } = new();

    public ApprovalsSettingsSnapshot ToSnapshot() => new()
    {
        Lifetime = Lifetime,
        MaxPendingPerCredential = MaxPendingPerCredential,
        MaxPendingPerUser = MaxPendingPerUser,
        ExecutingStaleAfter = ExecutingStaleAfter,
        ExecutionTimeout = ExecutionTimeout,
        RetentionDays = RetentionDays,
        Maintenance = new ApprovalsMaintenanceSettings(Maintenance.Interval),
    };
}

internal sealed class ApprovalsOptionsValidator : IValidateOptions<ApprovalsOptions>
{
    public ValidateOptionsResult Validate(string? name, ApprovalsOptions options)
    {
        var failures = ApprovalsSettingsValidator.Validate(options.ToSnapshot());
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

internal sealed class ApprovalsSettingsProvider(IOptionsMonitor<ApprovalsOptions> options) : IApprovalsSettings
{
    public ApprovalsSettingsSnapshot Current => options.CurrentValue.ToSnapshot();
}

/// <summary>
/// The bound section <c>Mcp:Confirmation</c>: the MCP adapter documents the setting, and Approvals, which issues the token,
/// reads it without referencing the adapter.
/// </summary>
public sealed class ConfirmationOptions
{
    public const string SectionName = "Mcp:Confirmation";

    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(5);
}

internal sealed class ConfirmationSettings(IOptions<ConfirmationOptions> options) : IConfirmationSettings
{
    public TimeSpan Lifetime => options.Value.Lifetime;
}
