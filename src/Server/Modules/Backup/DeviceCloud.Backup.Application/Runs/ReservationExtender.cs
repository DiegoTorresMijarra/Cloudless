using System.Collections.Concurrent;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Remembers, in memory, the expiry that Backup set for the reservation of each Run (Storage's own expiry is not readable from here). One per process.</summary>
public sealed class BackupReservationTracker
{
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, DateTimeOffset ExpiresAt)> last = new();

    /// <summary>True (and remembers the new expiry) when the reservation is due: never extended, or at most once per <paramref name="interval"/> and with less than half of the horizon left.</summary>
    public bool TryClaim(Guid runId, DateTimeOffset now, TimeSpan horizon, TimeSpan interval)
    {
        if (last.Count > 4096)
            foreach (var (key, entry) in last)
                if (now - entry.At > TimeSpan.FromDays(2)) last.TryRemove(key, out _);
        while (true)
        {
            if (!last.TryGetValue(runId, out var previous))
            {
                if (last.TryAdd(runId, (now, now + horizon))) return true;
                continue;
            }
            if (now - previous.At < interval) return false;
            if (previous.ExpiresAt - now >= horizon / 2) return false;
            if (last.TryUpdate(runId, (now, now + horizon), previous)) return true;
        }
    }
}

/// <summary>
/// Issue 0123, the single rule of backup.md 6.12 for the activity of a Run (batches and replans): extends the reservation to
/// <c>now + RunInactivityTimeout + ReservationExpiryMargin</c> when less than half of that is left and at most once per <c>ReservationExtendInterval</c>.
/// Best effort and after the commit of the activity: a failure never fails the call (Storage releases the expired reservations on its own, and
/// <see cref="ReconcileReservations"/> those of Runs that are over).
/// </summary>
public sealed class ReservationExtender(IStorageIngestion storage, IBackupSettings settings, BackupReservationTracker tracker, RunTerminator terminator, TimeProvider clock)
{
    /// <summary>
    /// Extends when due. Returns false when Storage says the reservation is gone (<c>Released</c> or <c>NotFound</c>): the Run has then been ended
    /// with <c>reservation_released</c> and the caller answers <c>run_not_active</c>. Any other failure is best effort (Storage releases expired reservations on its own).
    /// </summary>
    public async Task<bool> ExtendAsync(Guid runId, Guid? reservation, AuditPrincipal actor, string? sourceAddress, CancellationToken ct)
    {
        if (reservation is not { } id) return true;
        var s = settings.Current;
        var horizon = s.RunInactivityTimeout + s.ReservationExpiryMargin;
        var now = clock.GetUtcNow();
        if (!tracker.TryClaim(runId, now, horizon, s.ReservationExtendInterval)) return true;
        QuotaReservationExtendResult result;
        try
        {
            result = await storage.ExtendQuotaReservationAsync(id, now + horizon, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return true;
        }
        if (result == QuotaReservationExtendResult.Extended) return true;
        await terminator.TerminateAsync(runId, EndReasons.ReservationReleased, actor, sourceAddress, ct);
        return false;
    }
}
