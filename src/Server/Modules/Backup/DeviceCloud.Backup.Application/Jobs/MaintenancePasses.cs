using DeviceCloud.Backup.Application.PendingDeletions;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>One maintenance job of Backup (backup.md 6.12), runnable on schedule and on demand. <c>begun</c> receives the id of the record once the lock is taken.</summary>
public interface IMaintenancePass
{
    BackupMaintenanceKind Kind { get; }

    /// <summary>The kebab-case name of the kind, as in the URL of the manual run.</summary>
    string Name => MaintenanceAdministration.NameOf(Kind);

    Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null);
}

/// <summary>Issue 0123: one pass of <see cref="AbandonInactiveRuns"/> under the lock and its record.</summary>
public sealed class AbandonRunsPass(BackupMaintenance maintenance, AbandonInactiveRuns abandon) : IMaintenancePass
{
    public BackupMaintenanceKind Kind => BackupMaintenanceKind.AbandonRuns;

    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null) =>
        maintenance.RunAsync(Kind, async token =>
        {
            var r = await abandon.ExecuteAsync(token);
            return new Dictionary<string, int> { ["examined"] = r.Examined, ["inactive"] = r.Inactive, ["maxDuration"] = r.MaxDuration, ["errors"] = r.Errors };
        }, ct, begun);
}

/// <summary>Issue 0123: one pass of <see cref="ReconcileReservations"/> under the lock and its record.</summary>
public sealed class ReconcileReservationsPass(BackupMaintenance maintenance, ReconcileReservations reconcile) : IMaintenancePass
{
    public BackupMaintenanceKind Kind => BackupMaintenanceKind.ReconcileReservations;

    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null) =>
        maintenance.RunAsync(Kind, async token =>
        {
            var r = await reconcile.ExecuteAsync(token);
            return new Dictionary<string, int> { ["cleanupsFinished"] = r.CleanupsFinished, ["released"] = r.Released, ["errors"] = r.Errors };
        }, ct, begun);
}

/// <summary>Issue 0123: one pass of <see cref="PurgeRunEntries"/> under the lock and its record.</summary>
public sealed class PurgeRunEntriesPass(BackupMaintenance maintenance, PurgeRunEntries purge) : IMaintenancePass
{
    public BackupMaintenanceKind Kind => BackupMaintenanceKind.PurgeRunEntries;

    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null) =>
        maintenance.RunAsync(Kind, async token => new Dictionary<string, int> { ["entries"] = await purge.ExecuteAsync(token) }, ct, begun);
}

/// <summary>Issue 0123: one pass of <see cref="ExpirePendingDeletions"/> (0121) under the lock and its record.</summary>
public sealed class ExpirePendingDeletionsPass(BackupMaintenance maintenance, ExpirePendingDeletions expire) : IMaintenancePass
{
    public BackupMaintenanceKind Kind => BackupMaintenanceKind.ExpirePendingDeletions;

    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null) =>
        maintenance.RunAsync(Kind, async token => new Dictionary<string, int> { ["expired"] = await expire.ExecuteAsync(token) }, ct, begun);
}
