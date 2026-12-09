namespace DeviceCloud.Audit.Contracts;

/// <summary>Audit actions written by the Audit module itself (authorization.md 8.5).</summary>
public static class AuditAuditActions
{
    /// <summary>The retention pass deleted expired entries. Details: <c>deleted</c> (count) and <c>retentionDays</c>.</summary>
    public const string RetentionApplied = "audit.retention.applied";
}
