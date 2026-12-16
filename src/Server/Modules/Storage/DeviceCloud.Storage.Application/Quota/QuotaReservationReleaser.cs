using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Quota;

/// <summary>
/// Releases one reservation in its own transaction (storage.md 6.4 and 6.15): the counters first (Space, then user; a missing one is skipped, B4),
/// then the row. Shared by the release of <c>IStorageIngestion</c>, the expiry job and the deletion of a Space (issue 0102).
/// </summary>
public sealed class QuotaReservationReleaser(IUsageCounterStore counters, IQuotaReservationRepository reservations, IStorageUnitOfWork unitOfWork, TimeProvider time)
{
    /// <summary>Releases <paramref name="known"/> if it is still Active under the lock and returns the bytes freed (idempotent: 0 for what was already released).</summary>
    public Task<long> ReleaseAsync(QuotaReservation known, ReservationReleaseReason reason, CancellationToken ct) => ReleaseCoreAsync(known, reason, false, ct);

    /// <summary>Like <see cref="ReleaseAsync"/>, but only if the expiry is still due under the lock: a reservation extended after it was listed stays Active.</summary>
    public Task<long> ReleaseIfExpiredAsync(QuotaReservation known, CancellationToken ct) => ReleaseCoreAsync(known, ReservationReleaseReason.Expired, true, ct);

    private Task<long> ReleaseCoreAsync(QuotaReservation known, ReservationReleaseReason reason, bool onlyIfExpired, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(async token =>
        {
            await counters.LockAsync([UsageScope.ForSpace(known.SpaceId), UsageScope.ForUser(known.UserId)], false, token);
            if (await reservations.LockAsync(known.Id, token) is not { IsActive: true } locked)
                return 0L;
            var now = time.GetUtcNow();
            if (onlyIfExpired && locked.ExpiresAt > now)
                return 0L;
            var freed = locked.Release(reason, now);
            await reservations.UpdateAsync(locked, token);
            if (freed > 0)
            {
                await counters.AdjustReservedAsync(UsageScope.ForSpace(locked.SpaceId), -freed, token);
                await counters.AdjustReservedAsync(UsageScope.ForUser(locked.UserId), -freed, token);
            }
            return freed;
        }, ct);
}
