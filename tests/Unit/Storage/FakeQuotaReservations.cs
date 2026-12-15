using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>In-memory <see cref="IQuotaReservationRepository"/>; keeps the aggregates by reference like a tracked copy.</summary>
internal sealed class FakeQuotaReservations : IQuotaReservationRepository
{
    public Dictionary<QuotaReservationId, QuotaReservation> Items { get; } = [];

    /// <summary>Called when the reservation is locked (to assert the order against the counters).</summary>
    public Action<QuotaReservationId>? OnLock { get; set; }

    public Task<QuotaReservation?> FindByHolderAsync(ReservationHolder holder, CancellationToken ct) =>
        Task.FromResult(Items.Values.FirstOrDefault(r => r.Holder == holder));

    public Task<QuotaReservation?> LockAsync(QuotaReservationId id, CancellationToken ct)
    {
        OnLock?.Invoke(id);
        return Task.FromResult(Items.GetValueOrDefault(id));
    }

    public Task AddAsync(QuotaReservation reservation, CancellationToken ct)
    {
        if (Items.Values.Any(r => r.Holder == reservation.Holder))
            throw new StorageUniqueViolationException("holder");
        Items[reservation.Id] = reservation;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(QuotaReservation reservation, CancellationToken ct)
    {
        Items[reservation.Id] = reservation;
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<QuotaReservation> ListExpiredAsync(DateTimeOffset now)
    {
        await Task.CompletedTask;
        foreach (var r in Items.Values.Where(r => r.IsActive && r.ExpiresAt <= now).OrderBy(r => r.ExpiresAt).ToList())
            yield return r;
    }

    public IAsyncEnumerable<QuotaReservation> ListExpiredAsync(DateTimeOffset now, CancellationToken ct) => ListExpiredAsync(now);

    public async IAsyncEnumerable<QuotaReservation> ListActiveAsync(ReservationHolderKind kind, DateTimeOffset createdBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        foreach (var r in Items.Values.Where(r => r.IsActive && r.Holder.Kind == kind && r.CreatedAt < createdBefore).OrderBy(r => r.CreatedAt).ToList())
            yield return r;
    }

    public async IAsyncEnumerable<QuotaReservation> ListActiveBySpaceAsync(SpaceId space, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        foreach (var r in Items.Values.Where(r => r.IsActive && r.SpaceId == space).ToList())
            yield return r;
    }

    public Task<QuotaReservation?> GetAsync(QuotaReservationId id, CancellationToken ct) => Task.FromResult(Items.GetValueOrDefault(id));

    public Task<long> SumActiveAsync(UsageScope scope, CancellationToken ct) =>
        Task.FromResult(Items.Values.Where(r => r.IsActive && (scope.Type == QuotaScope.Space ? r.SpaceId.Value : r.UserId.Value) == scope.Id).Sum(r => r.RemainingBytes));
}
