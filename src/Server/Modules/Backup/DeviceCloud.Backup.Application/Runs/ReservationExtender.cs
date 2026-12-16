using System.Collections.Concurrent;
using DeviceCloud.Backup.Application.Settings;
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
/// <c>now + RunInactivityTimeout + ReservationExpiryMargin</c> when less than half of that is left and at most once per <see cref="ExtendInterval"/>.
/// Best effort and after the commit of the activity: a failure never fails the call (Storage releases the expired reservations on its own, and
/// <see cref="ReconcileReservations"/> those of Runs that are over).
/// </summary>
public sealed class ReservationExtender(IStorageIngestion storage, IBackupSettings settings, BackupReservationTracker tracker, TimeProvider clock)
{
    /// <summary>Backup has no setting for it: it is the <c>ReservationExtendInterval</c> default of Ingest (15 minutes).</summary>
    public static readonly TimeSpan ExtendInterval = TimeSpan.FromMinutes(15);

    public async Task ExtendAsync(Guid runId, Guid? reservation, CancellationToken ct)
    {
        if (reservation is not { } id) return;
        var s = settings.Current;
        var horizon = s.RunInactivityTimeout + s.ReservationExpiryMargin;
        var now = clock.GetUtcNow();
        if (!tracker.TryClaim(runId, now, horizon, ExtendInterval)) return;
        try
        {
            await storage.ExtendQuotaReservationAsync(id, now + horizon, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Best effort.
        }
    }
}
