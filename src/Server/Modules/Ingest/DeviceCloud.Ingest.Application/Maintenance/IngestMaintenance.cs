using System.Text.Json;
using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Maintenance;

public enum MaintenanceOutcome { Skipped, Succeeded, Failed }

public static class MaintenanceStatus
{
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
}

public sealed record IngestMaintenanceRecord(IngestMaintenanceKind Kind, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

/// <summary>The record of each pass of a periodic job (<c>IngestMaintenanceRun</c>, ingest.md 2.1). Each call saves on its own.</summary>
public interface IIngestMaintenanceRuns
{
    Task<Guid> BeginAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
    Task EndAsync(Guid id, string status, string stats, DateTimeOffset now, CancellationToken ct);
    /// <summary>Marks as Failed the Running records of the kind: with the lock held they belong to a process that died.</summary>
    Task<int> CloseOrphansAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
    /// <summary>The newest record of each kind that has one.</summary>
    Task<IReadOnlyList<IngestMaintenanceRecord>> ListLatestAsync(CancellationToken ct);
}

/// <summary>Issue 0124 (ingest.md 6.7): wraps a pass with the advisory lock and its run record, like Backup's maintenance.</summary>
public sealed class IngestMaintenance(IIngestMaintenanceLock gate, IIngestMaintenanceRuns records, TimeProvider clock)
{
    public const string FailedCode = "maintenance_failed";

    public async Task<MaintenanceOutcome> RunAsync(IngestMaintenanceKind kind, Func<CancellationToken, Task<IReadOnlyDictionary<string, int>>> work, CancellationToken ct)
    {
        await using var held = await gate.TryAcquireAsync(kind, ct);
        if (held is null) return MaintenanceOutcome.Skipped;
        await records.CloseOrphansAsync(kind, clock.GetUtcNow(), ct);
        var id = await records.BeginAsync(kind, clock.GetUtcNow(), ct);
        try
        {
            var stats = await work(ct);
            await records.EndAsync(id, MaintenanceStatus.Succeeded, JsonSerializer.Serialize(stats), clock.GetUtcNow(), ct);
            return MaintenanceOutcome.Succeeded;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await records.EndAsync(id, MaintenanceStatus.Failed, $"{{\"errorCode\":\"{FailedCode}\"}}", clock.GetUtcNow(), CancellationToken.None);
            return MaintenanceOutcome.Failed;
        }
    }
}

/// <summary>One periodic pass of Ingest, run by the schedule of <c>DeviceCloud.Jobs</c>.</summary>
public interface IIngestMaintenancePass
{
    Task<MaintenanceOutcome> RunAsync(CancellationToken ct);
}

/// <summary>The interval of each maintenance job, read from the settings each time so a change applies without a restart (the schedule of <c>DeviceCloud.Jobs</c> asks here, not the port).</summary>
public sealed class IngestMaintenanceSchedule(Ports.IIngestSettings settings)
{
    public TimeSpan ExpireInactiveUploads => settings.Current.Maintenance.ExpireInactiveUploads;
    public TimeSpan CleanStaging => settings.Current.Maintenance.CleanStaging;
}
