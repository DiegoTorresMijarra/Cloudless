namespace DeviceCloud.Audit.Application;

/// <summary>Retention of the audit (authorization.md 8.5 and 9). Keys <c>Audit:RetentionDays</c> and <c>Audit:Maintenance:RetentionInterval</c>.</summary>
public sealed record AuditRetentionSettings(int RetentionDays, TimeSpan RetentionInterval)
{
    public const int DefaultRetentionDays = 365;
    public const int MinRetentionDays = 30;
    public const int MaxRetentionDays = 3650;
    public static readonly TimeSpan DefaultRetentionInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan MinRetentionInterval = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaxRetentionInterval = TimeSpan.FromDays(7);

    public static AuditRetentionSettings Default { get; } = new(DefaultRetentionDays, DefaultRetentionInterval);

    /// <summary>Returns one message per invalid value, each naming its setting; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (RetentionDays < MinRetentionDays || RetentionDays > MaxRetentionDays)
            errors.Add($"Audit:RetentionDays must be between {MinRetentionDays} and {MaxRetentionDays} (got {RetentionDays}).");
        if (RetentionInterval < MinRetentionInterval || RetentionInterval > MaxRetentionInterval)
            errors.Add($"Audit:Maintenance:RetentionInterval must be between {MinRetentionInterval} and {MaxRetentionInterval} (got {RetentionInterval}).");
        return errors;
    }
}
