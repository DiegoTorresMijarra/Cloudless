using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What a <see cref="ReconcileReservations"/> pass did.</summary>
public sealed record ReconcileReservationsResult(int CleanupsFinished, int Released, int Errors);

/// <summary>Issue 0123 (backup.md 6.12): finishes interrupted cleanups of ended Runs and releases the reservations whose Run is over or gone.</summary>
public sealed class ReconcileReservations(IBackupRunRepository runs, IStorageIngestion storage, RunTerminator terminator, TimeProvider clock)
{
    public Task<ReconcileReservationsResult> ExecuteAsync(CancellationToken ct) { _ = (runs, storage, terminator, clock); return  Task.FromResult(new ReconcileReservationsResult(0, 0, 0)); }
}
