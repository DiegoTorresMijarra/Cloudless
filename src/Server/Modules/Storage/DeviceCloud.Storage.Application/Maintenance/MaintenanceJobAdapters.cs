using DeviceCloud.Storage.Application.Devices;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Spaces;

namespace DeviceCloud.Storage.Application.Maintenance;

public sealed record ReconcileFailure(string Step, Exception Error);

/// <summary>What <see cref="ReconcileWithIdentity"/> repaired, and the steps that failed.</summary>
public sealed record ReconcileResult(int PersonalSpaces, int OwnerInactiveMarks, int DeviceRoots, IReadOnlyList<ReconcileFailure> Failures);

/// <summary>
/// Repairs what Storage keeps in step with Identity (storage.md 6.13): the missing personal Spaces (0051), the owner-inactive marks (0067) and the missing
/// DeviceRoots (0054), in that order (a DeviceRoot goes under the personal Space). Each step has its own <c>try</c>: one that fails is reported and
/// does not skip the next, because the following pass repairs it.
/// </summary>
public sealed class ReconcileWithIdentity(PersonalSpaces personalSpaces, OwnerInactivity ownerInactivity, DeviceRoots deviceRoots)
{
    public async Task<ReconcileResult> ExecuteAsync(CancellationToken ct)
    {
        var failures = new List<ReconcileFailure>();
        var spaces = await StepAsync("personal Spaces", personalSpaces.ReconcileAsync, failures, ct);
        var marks = await StepAsync("owner-inactive marks", ownerInactivity.ReconcileAsync, failures, ct);
        var roots = await StepAsync("DeviceRoots", deviceRoots.ReconcileAsync, failures, ct);
        return new ReconcileResult(spaces, marks, roots, failures);
    }

    private static async Task<int> StepAsync(string step, Func<CancellationToken, Task<int>> run, List<ReconcileFailure> failures, CancellationToken ct)
    {
        try
        {
            return await run(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            failures.Add(new ReconcileFailure(step, e));
            return 0;
        }
    }
}

/// <summary><see cref="RunRetention"/> as a maintenance job.</summary>
public sealed class RetentionMaintenanceJob(RunRetention retention) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.Retention;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await retention.ExecuteAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["versionsPurged"] = r.VersionsPurged,
            ["filesAffected"] = r.FilesAffected,
            ["bytesFreed"] = r.BytesFreed,
            ["batches"] = r.Batches,
            ["failedBatches"] = r.FailedBatches,
        }, r.Interruption ?? (r.FailedBatches > 0 ? "partial_failure" : null), r.Error is null ? null : [r.Error]);
    }
}

/// <summary><see cref="PurgeTrash.ExecuteExpiredAsync"/> as a maintenance job (<c>trash-purge</c>).</summary>
public sealed class TrashPurgeMaintenanceJob(PurgeTrash purge) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.TrashPurge;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await purge.ExecuteExpiredAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["rootsPurged"] = r.RootsPurged,
            ["nodesPurged"] = r.NodesPurged,
            ["versionsPurged"] = r.VersionsPurged,
            ["bytesFreed"] = r.BytesFreed,
            ["batches"] = r.Batches,
            ["failedRoots"] = r.FailedRoots,
        }, r.Interruption ?? (r.FailedRoots > 0 ? "partial_failure" : null), r.Errors);
    }
}

/// <summary><see cref="SpaceDeletion.ProcessAsync"/> as a maintenance job (<c>space-deletion</c>, issue 0068).</summary>
public sealed class SpaceDeletionMaintenanceJob(SpaceDeletion deletion) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.SpaceDeletion;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await deletion.ProcessAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["spacesCompleted"] = r.SpacesCompleted,
            ["nodesPurged"] = r.NodesPurged,
            ["versionsPurged"] = r.VersionsPurged,
            ["bytesFreed"] = r.BytesFreed,
            ["batches"] = r.Batches,
            ["failedSpaces"] = r.FailedSpaces,
        }, r.Interruption ?? (r.FailedSpaces > 0 ? "partial_failure" : null), r.Errors);
    }
}

/// <summary><see cref="StorageQuotas.RecomputeUsageAsync"/> as a maintenance job.</summary>
public sealed class UsageRecomputeMaintenanceJob(StorageQuotas quotas) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.UsageRecompute;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await quotas.RecomputeUsageAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["scopes"] = r.Scopes,
            ["corrected"] = r.Corrected,
            ["failed"] = r.Failed,
        }, r.Failed > 0 ? "partial_failure" : null);
    }
}

/// <summary><see cref="ExpireQuotaReservations"/> as a maintenance job.</summary>
public sealed class QuotaReservationsMaintenanceJob(ExpireQuotaReservations expire) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.QuotaReservations;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await expire.ExecuteAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["released"] = r.Released,
            ["bytesFreed"] = r.BytesFreed,
            ["failed"] = r.Failed,
        }, r.Failed > 0 ? "partial_failure" : null);
    }
}

/// <summary><see cref="ReconcileWithIdentity"/> as a maintenance job.</summary>
public sealed class ReconcileMaintenanceJob(ReconcileWithIdentity reconcile) : IMaintenanceJob
{
    public MaintenanceKind Kind => MaintenanceKind.Reconcile;

    public async Task<MaintenanceJobResult> RunAsync(CancellationToken ct)
    {
        var r = await reconcile.ExecuteAsync(ct);
        return new MaintenanceJobResult(new Dictionary<string, long>
        {
            ["personalSpaces"] = r.PersonalSpaces,
            ["ownerInactiveMarks"] = r.OwnerInactiveMarks,
            ["deviceRoots"] = r.DeviceRoots,
            ["failedSteps"] = r.Failures.Count,
        }, r.Failures.Count > 0 ? "partial_failure" : null, r.Failures.Select(f => f.Error).ToList());
    }
}
