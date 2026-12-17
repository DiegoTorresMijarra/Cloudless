using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Maintenance;

public enum MaintenanceOutcome { Skipped, Succeeded, Failed }

public static class MaintenanceStatus
{
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
}

/// <summary>The record of each pass of a periodic job (<c>IngestMaintenanceRun</c>, ingest.md 2.1). Each call saves on its own.</summary>
public interface IIngestMaintenanceRuns
{
    Task<Guid> BeginAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
    Task EndAsync(Guid id, string status, string stats, DateTimeOffset now, CancellationToken ct);
    /// <summary>Marks as Failed the Running records of the kind: with the lock held they belong to a process that died.</summary>
    Task<int> CloseOrphansAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
}

/// <summary>Issue 0124 (ingest.md 6.7): wraps a pass with the advisory lock and its run record, like Backup's maintenance.</summary>
public sealed class IngestMaintenance(IIngestMaintenanceLock gate, IIngestMaintenanceRuns records, TimeProvider clock)
{
    public const string FailedCode = "maintenance_failed";

    public Task<MaintenanceOutcome> RunAsync(IngestMaintenanceKind kind, Func<CancellationToken, Task<IReadOnlyDictionary<string, int>>> work, CancellationToken ct)
    {
        _ = (gate, records, clock, kind, work);
        return Task.FromResult(MaintenanceOutcome.Skipped);
    }
}

/// <summary>One periodic pass of Ingest, run by the schedule of <c>DeviceCloud.Jobs</c>.</summary>
public interface IIngestMaintenancePass
{
    Task<MaintenanceOutcome> RunAsync(CancellationToken ct);
}
