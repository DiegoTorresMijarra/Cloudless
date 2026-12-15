using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Quota;

/// <summary>Reserve, extend, release and list quota reservations (storage.md 2.7 and 3.3). Order of locks: Space (shared), counters, reservation (6.4).</summary>
internal sealed class QuotaReservationUseCases(
    ISpaceRepository spaces,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IQuotaReservationRepository reservations,
    IStorageUnitOfWork unitOfWork,
    TimeProvider time)
{
    public async Task<QuotaReservationResult> ReserveAsync(QuotaReservationRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<ReservationHolderKind>(request.HolderKind, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException($"Unknown holder kind '{request.HolderKind}'.", nameof(request));
        if (request.Bytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "A reservation reserves at least one byte.");
        var holder = new ReservationHolder(kind, request.HolderId);
        var spaceId = new SpaceId(request.SpaceId);
        var userId = new UserId(request.UserId);
        try
        {
            return await unitOfWork.ExecuteAsync(async token =>
            {
                if (await spaces.LockStateSharedAsync(spaceId, token) is not SpaceState.Active)
                    return new QuotaReservationResult.SpaceDeleting();

                var spaceScope = UsageScope.ForSpace(spaceId);
                var userScope = UsageScope.ForUser(userId);
                await counters.LockAsync([spaceScope, userScope], true, token);

                if (await reservations.FindByHolderAsync(holder, token) is { } existing)
                    return existing.IsActive ? new QuotaReservationResult.Reserved(existing.Id.Value) : (QuotaReservationResult)new QuotaReservationResult.Released();

                var shortfalls = new List<QuotaShortfall>();
                await CheckAsync(spaceScope, "space", (await spaces.GetAsync(spaceId, token))?.QuotaBytes, request.Bytes, shortfalls, token);
                await CheckAsync(userScope, "user", (await userQuotas.GetAsync(userId, token))?.QuotaBytes, request.Bytes, shortfalls, token);
                if (shortfalls.Count > 0)
                    return new QuotaReservationResult.Insufficient(shortfalls);

                var reservation = QuotaReservation.Create(holder, spaceId, userId, request.Bytes, time.GetUtcNow(), request.ExpiresAt);
                await counters.AdjustReservedAsync(spaceScope, request.Bytes, token);
                await counters.AdjustReservedAsync(userScope, request.Bytes, token);
                await reservations.AddAsync(reservation, token);
                return new QuotaReservationResult.Reserved(reservation.Id.Value);
            }, ct);
        }
        catch (StorageBusyException)
        {
            return new QuotaReservationResult.Busy();
        }
    }

    private async Task CheckAsync(UsageScope scope, string name, long? quota, long bytes, List<QuotaShortfall> shortfalls, CancellationToken ct)
    {
        if (quota is not { } limit)
            return;
        var snapshot = await counters.GetAsync(scope, ct);
        var available = Math.Max(0, limit - snapshot.UsedBytes - snapshot.ReservedBytes);
        if (bytes > available)
            shortfalls.Add(new QuotaShortfall(name, bytes, available, bytes - available));
    }

    public async Task ExtendAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct)
    {
        var id = new QuotaReservationId(reservationId);
        var known = await reservations.GetAsync(id, ct);
        if (known is not { IsActive: true })
            return;
        await unitOfWork.ExecuteAsync(async token =>
        {
            await counters.LockAsync([UsageScope.ForSpace(known.SpaceId), UsageScope.ForUser(known.UserId)], false, token);
            if (await reservations.LockAsync(id, token) is { } locked && locked.Extend(expiresAt) == ReservationOutcome.Applied)
                await reservations.UpdateAsync(locked, token);
            return 0;
        }, ct);
    }

    public async Task<long> ReleaseAsync(string holderKind, Guid holderId, string reason, CancellationToken ct)
    {
        if (!Enum.TryParse<ReservationHolderKind>(holderKind, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException($"Unknown holder kind '{holderKind}'.", nameof(holderKind));
        if (!Enum.TryParse<ReservationReleaseReason>(reason, out var why) || !Enum.IsDefined(why))
            throw new ArgumentException($"Unknown release reason '{reason}'.", nameof(reason));
        var holder = new ReservationHolder(kind, holderId);
        var known = await reservations.FindByHolderAsync(holder, ct);
        if (known is not { IsActive: true })
            return 0;
        return await ReleaseLockedAsync(known, why, ct);
    }

    /// <summary>Releases one reservation in its own transaction: counters first, then the row (idempotent: what was already released frees nothing).</summary>
    public Task<long> ReleaseLockedAsync(QuotaReservation known, ReservationReleaseReason reason, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(async token =>
        {
            await counters.LockAsync([UsageScope.ForSpace(known.SpaceId), UsageScope.ForUser(known.UserId)], false, token);
            if (await reservations.LockAsync(known.Id, token) is not { IsActive: true } locked)
                return 0L;
            var freed = locked.Release(reason, time.GetUtcNow());
            await reservations.UpdateAsync(locked, token);
            if (freed > 0)
            {
                await counters.AdjustReservedAsync(UsageScope.ForSpace(locked.SpaceId), -freed, token);
                await counters.AdjustReservedAsync(UsageScope.ForUser(locked.UserId), -freed, token);
            }
            return freed;
        }, ct);

    public async IAsyncEnumerable<QuotaReservationInfo> ListActiveAsync(string holderKind, DateTimeOffset createdBefore,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (!Enum.TryParse<ReservationHolderKind>(holderKind, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException($"Unknown holder kind '{holderKind}'.", nameof(holderKind));
        await foreach (var r in reservations.ListActiveAsync(kind, createdBefore, ct))
            yield return new QuotaReservationInfo(r.Id.Value, r.Holder.Kind.ToString(), r.Holder.Id, r.SpaceId.Value, r.UserId.Value, r.RemainingBytes, r.CreatedAt, r.ExpiresAt);
    }
}
