using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What a <see cref="ReconcileReservations"/> pass did.</summary>
public sealed record ReconcileReservationsResult(int CleanupsFinished, int Released, int Errors);

/// <summary>
/// Issue 0123 (backup.md 6.12). First it finishes the interrupted cleanups (N8): ended Runs without <c>CleanupCompletedAt</c> get their uploads cancelled and
/// their reservation released through <see cref="RunTerminator.FinishAsync"/>. Then it lists the active reservations of Backup (older than a grace period, so a
/// Run that is being opened is not touched) and releases with reason <c>Reconciled</c> those whose Run is over or no longer exists. Idempotent; an item that
/// fails is counted and the pass goes on.
/// </summary>
public sealed class ReconcileReservations(IBackupRunRepository runs, IStorageIngestion storage, RunTerminator terminator, TimeProvider clock)
{
    /// <summary>A reservation younger than this is not examined: its Run may still be committing.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

    public async Task<ReconcileReservationsResult> ExecuteAsync(CancellationToken ct)
    {
        int cleanups = 0, released = 0, errors = 0;

        var pending = new List<BackupRun>();
        await foreach (var run in runs.ListTerminalWithPendingCleanupAsync(ct).WithCancellation(ct)) pending.Add(run);
        foreach (var run in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await terminator.FinishAsync(new RunEnding(run, false), AuditPrincipal.System, null);
                if (run.CleanupCompletedAt is not null) cleanups++; else errors++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errors++;
            }
        }

        var reservations = new List<QuotaReservationInfo>();
        await foreach (var reservation in storage.ListActiveQuotaReservationsAsync(RunTerminator.HolderKind, clock.GetUtcNow() - Grace, ct).WithCancellation(ct))
            reservations.Add(reservation);
        foreach (var reservation in reservations)
        {
            try
            {
                var run = await runs.GetAsync(new BackupRunId(reservation.HolderId), ct);
                if (run is { IsActive: true }) continue;
                await storage.ReleaseQuotaReservationAsync(RunTerminator.HolderKind, reservation.HolderId, "Reconciled", ct);
                released++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errors++;
            }
        }
        return new ReconcileReservationsResult(cleanups, released, errors);
    }
}
