using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

internal sealed class QuotaReservationRepository(StorageDbContext db, IStorageLockHook hook) : IQuotaReservationRepository
{
    private static QuotaReservation ToDomain(QuotaReservationRow r) => new(new QuotaReservationId(r.Id), new ReservationHolder(r.HolderKind, r.HolderId),
        new SpaceId(r.SpaceId), new UserId(r.UserId), r.ReservedBytes, r.RemainingBytes, r.State, r.CreatedAt, r.ExpiresAt, r.ReleasedAt, r.ReleaseReason);

    public async Task<QuotaReservation?> FindByHolderAsync(ReservationHolder holder, CancellationToken ct)
    {
        var kind = holder.Kind;
        var id = holder.Id;
        var r = await db.QuotaReservations.AsNoTracking().FirstOrDefaultAsync(x => x.HolderKind == kind && x.HolderId == id, ct);
        return r is null ? null : ToDomain(r);
    }

    public async Task<QuotaReservation?> LockAsync(QuotaReservationId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        var value = id.Value;
        var r = (await db.QuotaReservations.FromSql($"SELECT * FROM storage.quota_reservations WHERE \"Id\" = {value} FOR UPDATE").AsNoTracking().ToListAsync(ct)).FirstOrDefault();
        if (r is null) return null;
        await hook.AfterLockAsync(StorageLockPoints.Reservation, value.ToString("D"), ct);
        return ToDomain(r);
    }

    public Task AddAsync(QuotaReservation q, CancellationToken ct) => PersistenceErrors.TranslatingAsync(async () =>
    {
        db.QuotaReservations.Add(new QuotaReservationRow
        {
            Id = q.Id.Value, HolderKind = q.Holder.Kind, HolderId = q.Holder.Id, SpaceId = q.SpaceId.Value, UserId = q.UserId.Value,
            ReservedBytes = q.ReservedBytes, RemainingBytes = q.RemainingBytes, State = q.State, CreatedAt = q.CreatedAt, ExpiresAt = q.ExpiresAt,
            ReleasedAt = q.ReleasedAt, ReleaseReason = q.ReleaseReason,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
        return 0;
    });

    public async Task UpdateAsync(QuotaReservation q, CancellationToken ct)
    {
        var id = q.Id.Value;
        var remaining = q.RemainingBytes;
        var state = q.State;
        var expires = q.ExpiresAt;
        var releasedAt = q.ReleasedAt;
        var reason = q.ReleaseReason;
        await db.QuotaReservations.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RemainingBytes, remaining)
            .SetProperty(x => x.State, state)
            .SetProperty(x => x.ExpiresAt, expires)
            .SetProperty(x => x.ReleasedAt, releasedAt)
            .SetProperty(x => x.ReleaseReason, reason), ct);
    }

    public async IAsyncEnumerable<QuotaReservation> ListExpiredAsync(DateTimeOffset now, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var rows = await db.QuotaReservations.AsNoTracking().Where(x => x.State == ReservationState.Active && x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt).ThenBy(x => x.Id).ToListAsync(ct);
        foreach (var r in rows) yield return ToDomain(r);
    }

    public async IAsyncEnumerable<QuotaReservation> ListActiveAsync(ReservationHolderKind kind, DateTimeOffset createdBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var rows = await db.QuotaReservations.AsNoTracking().Where(x => x.State == ReservationState.Active && x.HolderKind == kind && x.CreatedAt < createdBefore)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        foreach (var r in rows) yield return ToDomain(r);
    }

    public async IAsyncEnumerable<QuotaReservation> ListActiveBySpaceAsync(SpaceId space, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var id = space.Value;
        var rows = await db.QuotaReservations.AsNoTracking().Where(x => x.State == ReservationState.Active && x.SpaceId == id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        foreach (var r in rows) yield return ToDomain(r);
    }

    public async Task<QuotaReservation?> GetAsync(QuotaReservationId id, CancellationToken ct)
    {
        var value = id.Value;
        var r = await db.QuotaReservations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == value, ct);
        return r is null ? null : ToDomain(r);
    }

    public async Task<long> SumActiveAsync(UsageScope scope, CancellationToken ct)
    {
        var id = scope.Id;
        var query = db.QuotaReservations.Where(x => x.State == ReservationState.Active);
        query = scope.Type == QuotaScope.Space ? query.Where(x => x.SpaceId == id) : query.Where(x => x.UserId == id);
        return await query.SumAsync(x => (long?)x.RemainingBytes, ct) ?? 0;
    }
}
