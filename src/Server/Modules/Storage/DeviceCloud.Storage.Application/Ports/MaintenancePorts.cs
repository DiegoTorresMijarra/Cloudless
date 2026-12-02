namespace DeviceCloud.Storage.Application.Ports;

/// <summary>The maintenance jobs of storage.md 6.13 as <c>MaintenanceRun.Kind</c> (section 2.1).</summary>
public enum MaintenanceKind
{
    Retention,
    TrashPurge,
    BlobGc,
    UsageRecompute,
    Reconcile,
    SpaceDeletion,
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

/// <summary>Persistence of <see cref="MaintenanceRun"/>. Rows are written outside the business transactions: the table has no contention (level 6 of storage.md 6.4).</summary>
public interface IMaintenanceRunRepository
{
    /// <summary>Inserts a <see cref="MaintenanceStatus.Running"/> row.</summary>
    Task<MaintenanceRun> StartAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct);

    Task CompleteAsync(Guid id, MaintenanceStatus status, IReadOnlyDictionary<string, long> stats, string? errorCode, DateTimeOffset at, CancellationToken ct);

    /// <summary>
    /// Marks as <see cref="MaintenanceStatus.Failed"/> (<c>interrupted</c>) the <c>Running</c> rows of the kind. Call it only holding the
    /// <see cref="IMaintenanceLock"/> of the kind: then nobody runs it and those rows belong to a process that died.
    /// </summary>
    Task<int> FailInterruptedAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct);

    Task<MaintenanceRun?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>The newest runs first (<c>StartedAt</c> descending), of one kind or of all.</summary>
    Task<IReadOnlyList<MaintenanceRun>> ListAsync(MaintenanceKind? kind, int limit, CancellationToken ct);
}

/// <summary>
/// At most one run of each kind at a time, across processes: a session <c>pg_advisory_lock</c> on a dedicated connection opened outside the
/// pool and held until the returned handle is disposed (a pool reset would release it otherwise). Null if the kind is already running.
/// </summary>
public interface IMaintenanceLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(MaintenanceKind kind, CancellationToken ct);
}
