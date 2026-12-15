namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>The maintenance jobs of storage.md 6.13 as <c>MaintenanceRun.Kind</c> (section 2.1).</summary>
public enum MaintenanceKind
{
    Retention,
    TrashPurge,
    BlobGc,
    UsageRecompute,
    Reconcile,
    SpaceDeletion,
    QuotaReservations,
}

public enum MaintenanceStatus
{
    Running,
    Succeeded,
    Failed,
}

/// <summary>
/// One pass of a maintenance job (storage.md 2.1). <see cref="Stats"/> are the counters of the job (<c>versionsPurged</c>, <c>scopes</c>...);
/// <see cref="ErrorCode"/> is a stable code, only on <see cref="MaintenanceStatus.Failed"/>.
/// </summary>
public sealed record MaintenanceRun(
    Guid Id,
    MaintenanceKind Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    MaintenanceStatus Status,
    IReadOnlyDictionary<string, long> Stats,
    string? ErrorCode);
