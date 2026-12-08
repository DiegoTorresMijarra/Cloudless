namespace DeviceCloud.Authorization.Application.Settings;

public sealed record TransactionRetrySettings(int MaxAttempts, TimeSpan BaseDelay);

/// <summary>The <c>Authorization</c> section of authorization.md 9 (the <c>Audit:*</c> settings belong to the Audit module).</summary>
public sealed record AuthorizationSettingsSnapshot
{
    public int MaxAcesPerNode { get; init; } = 256;
    public int MaxConcurrentAclMutations { get; init; } = 4;
    public TimeSpan AclMutationQueueTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public int AncestorRecheckAttempts { get; init; } = 3;
    public TransactionRetrySettings TransactionRetry { get; init; } = new(3, TimeSpan.FromMilliseconds(50));
    public int SharedWithMePageMaxSize { get; init; } = 200;
    public TimeSpan MaintenanceReconcileInterval { get; init; } = TimeSpan.FromDays(7);
}

/// <summary>Range validation of the settings. Messages name the setting as <c>Authorization:Name</c> and give the allowed range.</summary>
public static class AuthorizationSettingsValidator
{
    public static IReadOnlyList<string> Validate(AuthorizationSettingsSnapshot s)
    {
        var errors = new List<string>();
        Range(errors, "MaxAcesPerNode", s.MaxAcesPerNode, 16, 4096);
        Range(errors, "MaxConcurrentAclMutations", s.MaxConcurrentAclMutations, 1, 64);
        Range(errors, "AclMutationQueueTimeout", s.AclMutationQueueTimeout, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        Range(errors, "AncestorRecheckAttempts", s.AncestorRecheckAttempts, 1, 10);
        Range(errors, "TransactionRetry:MaxAttempts", s.TransactionRetry.MaxAttempts, 1, 10);
        Range(errors, "TransactionRetry:BaseDelay", s.TransactionRetry.BaseDelay, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1000));
        Range(errors, "SharedWithMePageMaxSize", s.SharedWithMePageMaxSize, 50, 1000);
        Range(errors, "Maintenance:ReconcileInterval", s.MaintenanceReconcileInterval, TimeSpan.FromHours(1), TimeSpan.FromDays(30));
        return errors;
    }

    private static void Range(List<string> errors, string name, TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min || value > max)
            errors.Add($"Authorization:{name} must be between {min} and {max} (got {value}).");
    }

    private static void Range(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"Authorization:{name} must be between {min} and {max} (got {value}).");
    }
}
