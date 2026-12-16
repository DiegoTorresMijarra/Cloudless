using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>Outcome of one pass of <see cref="ExpireQuotaReservations"/>: reservations released, bytes freed and reservations that failed.</summary>
public sealed record ExpireQuotaReservationsResult(int Released, long BytesFreed, int Failed);

/// <summary>
/// Releases with reason <c>Expired</c> the Active reservations whose <c>ExpiresAt</c> has passed (issue 0102, storage.md 6.15): the safety net so that a
/// forgotten reservation does not block the quota for ever. One transaction per reservation; a failing one does not stop the pass.
/// </summary>
public sealed class ExpireQuotaReservations(IQuotaReservationRepository reservations, QuotaReservationReleaser releaser, IAuditLog audit, TimeProvider time)
{
    public async Task<ExpireQuotaReservationsResult> ExecuteAsync(CancellationToken ct)
    {
        var due = new List<QuotaReservation>();
        await foreach (var r in reservations.ListExpiredAsync(time.GetUtcNow(), ct))
            due.Add(r);
        var released = 0;
        var failed = 0;
        long bytes = 0;
        foreach (var reservation in due)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Re-checked under the lock: an extension or a commit between the listing and now wins.
                var freed = await releaser.ReleaseIfExpiredAsync(reservation, ct);
                if (freed > 0)
                {
                    released++;
                    bytes += freed;
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                failed++;
            }
        }
        if (released > 0)
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.QuotaReservationsExpired, AuditOutcome.Succeeded,
                null, null, new Dictionary<string, string>
                {
                    ["count"] = released.ToString(CultureInfo.InvariantCulture),
                    ["bytes"] = bytes.ToString(CultureInfo.InvariantCulture),
                }, null), ct);
        return new ExpireQuotaReservationsResult(released, bytes, failed);
    }
}
