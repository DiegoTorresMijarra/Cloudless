namespace DeviceCloud.Audit.Application;

/// <summary>Aggregation windows (authorization.md 8.3). Keys <c>Audit:DenialAggregationWindow</c> and <c>Audit:PrivilegedAccessAggregationWindow</c>.</summary>
public sealed record AuditAggregationSettings(TimeSpan DenialWindow, TimeSpan PrivilegedAccessWindow)
{
    public static readonly TimeSpan DefaultDenialWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MinDenialWindow = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxDenialWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan DefaultPrivilegedAccessWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinPrivilegedAccessWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxPrivilegedAccessWindow = TimeSpan.FromHours(24);

    public static AuditAggregationSettings Default { get; } = new(DefaultDenialWindow, DefaultPrivilegedAccessWindow);

    /// <summary>Returns one message per invalid value, each naming its setting; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (DenialWindow < MinDenialWindow || DenialWindow > MaxDenialWindow)
            errors.Add($"Audit:DenialAggregationWindow must be between {MinDenialWindow} and {MaxDenialWindow} (got {DenialWindow}).");
        if (PrivilegedAccessWindow < MinPrivilegedAccessWindow || PrivilegedAccessWindow > MaxPrivilegedAccessWindow)
            errors.Add($"Audit:PrivilegedAccessAggregationWindow must be between {MinPrivilegedAccessWindow} and {MaxPrivilegedAccessWindow} (got {PrivilegedAccessWindow}).");
        return errors;
    }
}
