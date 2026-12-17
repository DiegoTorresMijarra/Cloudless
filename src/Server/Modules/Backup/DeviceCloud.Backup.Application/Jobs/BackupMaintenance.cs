using System.Text.Json;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

public enum MaintenanceOutcome { Skipped, Succeeded, Failed }

/// <summary>
/// Issue 0122 (backup.md 6.12): wraps a maintenance pass with the advisory lock (one instance at a time) and its <see cref="BackupMaintenanceRun"/> record.
/// A pass whose lock is taken is skipped without a record; a failing pass is recorded with the stable code <c>maintenance_failed</c> (never the exception
/// text) and never throws, so the schedule survives; only a cancellation from the caller propagates. Orphan records left Running by a crash are closed first.
/// </summary>
public sealed class BackupMaintenance(IBackupMaintenanceLock gate, IBackupMaintenanceRuns records, TimeProvider clock)
{
    public const string FailedCode = "maintenance_failed";

    public async Task<MaintenanceOutcome> RunAsync(BackupMaintenanceKind kind, Func<CancellationToken, Task<IReadOnlyDictionary<string, int>>> work, CancellationToken ct,
        Action<Guid>? begun = null)
    {
        var held = await gate.TryAcquireAsync(kind, ct);
        if (held is null) return MaintenanceOutcome.Skipped;
        await using (held)
        {
            await records.CloseOrphansAsync(kind, clock.GetUtcNow(), ct);
            var record = await records.BeginAsync(kind, clock.GetUtcNow(), ct);
            begun?.Invoke(record.Id);
            try
            {
                var stats = await work(ct);
                await records.EndAsync(record.Id, MaintenanceStatus.Succeeded, JsonSerializer.Serialize(stats), clock.GetUtcNow(), ct);
                return MaintenanceOutcome.Succeeded;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                await records.EndAsync(record.Id, MaintenanceStatus.Failed, JsonSerializer.Serialize(new Dictionary<string, string> { ["errorCode"] = FailedCode }), clock.GetUtcNow(), ct);
                return MaintenanceOutcome.Failed;
            }
        }
    }
}
