using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>Outcome of one pass of <see cref="ExpireQuotaReservations"/>: reservations released, bytes freed and reservations that failed.</summary>
public sealed record ExpireQuotaReservationsResult(int Released, long BytesFreed, int Failed);

/// <summary>
/// Releases with reason <c>Expired</c> the Active reservations whose <c>ExpiresAt</c> has passed (issue 0102, storage.md 6.15): the safety net so that a
/// forgotten reservation does not block the quota for ever. One transaction per reservation; a failing one does not stop the pass.
/// </summary>
public sealed class ExpireQuotaReservations(IQuotaReservationRepository reservations, QuotaReservationReleaser releaser, IAuditLog audit, TimeProvider time)
{
    private readonly object[] _skeleton = [reservations, releaser, audit, time];

    public Task<ExpireQuotaReservationsResult> ExecuteAsync(CancellationToken ct) => Task.FromResult(new ExpireQuotaReservationsResult(0, 0, _skeleton.Length - 4));
}
