namespace DeviceCloud.Approvals.Application.Settings;

/// <summary>The ranges of approvals.md section 11. Each failure names the setting.</summary>
public static class ApprovalsSettingsValidator
{
    public static IReadOnlyList<string> Validate(ApprovalsSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var failures = new List<string>();

        void Range<T>(string name, T value, T min, T max) where T : IComparable<T>
        {
            if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
                failures.Add($"Approvals:{name} must be between {min} and {max}, and is {value}.");
        }

        Range("Lifetime", settings.Lifetime, TimeSpan.FromMinutes(5), TimeSpan.FromHours(24));
        Range("MaxPendingPerCredential", settings.MaxPendingPerCredential, 1, 100);
        Range("MaxPendingPerUser", settings.MaxPendingPerUser, 1, 1000);
        Range("ExecutingStaleAfter", settings.ExecutingStaleAfter, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(60));
        Range("ExecutionTimeout", settings.ExecutionTimeout, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(10));
        Range("RetentionDays", settings.RetentionDays, 7, 3650);
        Range("Maintenance:Interval", settings.Maintenance.Interval, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(10));
        if (settings.ExecutionTimeout > settings.ExecutingStaleAfter / 2)
        {
            failures.Add($"Approvals:ExecutionTimeout ({settings.ExecutionTimeout}) must be at most half of " +
                         $"Approvals:ExecutingStaleAfter ({settings.ExecutingStaleAfter}).");
        }

        return failures;
    }
}
