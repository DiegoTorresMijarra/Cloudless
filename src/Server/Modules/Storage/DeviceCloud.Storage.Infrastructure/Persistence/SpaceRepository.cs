using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// <see cref="ISpaceRepository"/> over PostgreSQL. Spaces read through <see cref="GetAsync"/> stay tracked by the scoped context, so
/// <see cref="UpdateAsync"/> checks the <c>xmin</c> that was read (optimistic concurrency) without the domain knowing it. The
/// <c>xmin</c> is remembered by Space Id: a retried unit of work clears the tracker, and without it the update would read the row again
/// and overwrite a change made by another writer in between.
/// </summary>
internal sealed class SpaceRepository(StorageDbContext db) : ISpaceRepository
{
    private readonly Dictionary<Guid, uint> _loaded = [];

    private SpaceRow? Remember(SpaceRow? row)
    {
        if (row is not null)
            if (db.Database.CurrentTransaction is null) // committed by this call; inside a unit of work the commit is still to come
                _loaded[row.Id] = db.Entry(row).Property<uint>(StorageDbContext.RowVersion).CurrentValue;
        return row;
    }

    public async Task<Space?> GetAsync(SpaceId id, CancellationToken ct) =>
        Remember(await db.Spaces.FirstOrDefaultAsync(s => s.Id == id.Value, ct))?.ToDomain();

    public async Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct)
    {
        var value = id.Value;
        if (db.Spaces.Local.FirstOrDefault(r => r.Id == value) is { } stale)
            db.Entry(stale).State = EntityState.Detached; // the copy read before the lock may be old: the row is read again, with its current xmin
        var rows = await db.Spaces.FromSql($"SELECT s.*, s.xmin FROM storage.spaces s WHERE s.\"Id\" = {value} FOR NO KEY UPDATE").ToListAsync(ct);
        return Remember(rows.SingleOrDefault())?.ToDomain();
    }

    public async Task<SpaceState?> LockStateSharedAsync(SpaceId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockStateSharedAsync));
        var value = id.Value;
        var states = await db.Database.SqlQuery<string>($"SELECT s.\"State\" AS \"Value\" FROM storage.spaces s WHERE s.\"Id\" = {value} FOR SHARE").ToListAsync(ct);
        return states.Count == 0 ? null : Enum.Parse<SpaceState>(states[0]);
    }

    public async Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct) =>
        Remember(await db.Spaces.FirstOrDefaultAsync(s => s.OwnerUserId == owner.Value && s.Kind == SpaceKind.Personal, ct))?.ToDomain();

    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) =>
        db.Spaces.AsNoTracking().AnyAsync(s => s.NormalizedName == normalizedName, ct);

    public async Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct)
    {
        var q = db.Spaces.AsNoTracking().AsQueryable();
        if (query.Owner is { } owner) q = q.Where(s => s.OwnerUserId == owner.Value);
        if (query.State is { } state) q = q.Where(s => s.State == state);
        if (query.OwnerInactive is { } inactive) q = q.Where(s => (s.OwnerInactiveSince != null) == inactive);
        return (await q.OrderBy(s => s.NormalizedName).ToListAsync(ct)).Select(r => r.ToDomain()).ToList();
    }

    public Task AddAsync(Space space, Node root, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(async () =>
        {
            await Transactions.AtomicAsync(db, async () =>
            {
                var spaceRow = SpaceRow.From(space);
                var rootRow = NodeRow.From(root);
                db.Spaces.Add(spaceRow);
                await db.SaveChangesAsync(ct); // the Space first: the root Node references it
                db.Nodes.Add(rootRow);
                await db.SaveChangesAsync(ct);
                db.Entry(rootRow).State = EntityState.Detached;
                var id = root.Id.Value;
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO storage.node_closure (\"AncestorId\", \"DescendantId\", \"Depth\") VALUES ({id}, {id}, 0)", ct);
            }, ct);
            return 0;
        });

    public async Task UpdateAsync(Space space, CancellationToken ct)
    {
        var tracked = db.Spaces.Local.Any(r => r.Id == space.Id.Value);
        var row = await db.Spaces.FirstOrDefaultAsync(s => s.Id == space.Id.Value, ct)
                  ?? throw new InvalidOperationException($"Space {space.Id.Value} does not exist.");
        var renamed = row.Name != space.Name.Value;
        // A tracked row already carries the version it was read (or written) with; a row read again after the tracker was cleared (retry) does not.
        if (!tracked && _loaded.TryGetValue(row.Id, out var loaded))
            db.Entry(row).Property<uint>(StorageDbContext.RowVersion).OriginalValue = loaded; // the version this writer read, not the current one
        row.CopyFrom(space);
        try
        {
            await PersistenceErrors.TranslatingAsync(async () =>
            {
                await Transactions.AtomicAsync(db, async () =>
                {
                    await db.SaveChangesAsync(ct);
                    if (renamed) // the root Node carries the name of its Space
                    {
                        var root = space.RootNodeId.Value;
                        var name = space.Name.Value;
                        var normalized = space.Name.NormalizedName;
                        var now = space.UpdatedAt;
                        await db.Database.ExecuteSqlAsync($"""
                            UPDATE storage.nodes SET "Name" = {name}, "NormalizedName" = {normalized}, "UpdatedAt" = {now} WHERE "Id" = {root}
                            """, ct);
                    }
                }, ct);
                return 0;
            });
            _loaded[row.Id] = db.Entry(row).Property<uint>(StorageDbContext.RowVersion).CurrentValue;
        }
        catch (DbUpdateConcurrencyException e)
        {
            db.ChangeTracker.Clear();
            throw new StorageConcurrencyException($"Space {space.Id.Value} was changed by another writer.", e);
        }
    }

    public async Task RemoveAsync(SpaceId id, CancellationToken ct)
    {
        await Transactions.AtomicAsync(db, async () =>
        {
            var space = id.Value;
            var row = await db.Spaces.AsNoTracking().FirstOrDefaultAsync(s => s.Id == space, ct);
            if (row is null) return;
            var root = row.RootNodeId;
            if (await db.Nodes.AnyAsync(n => n.SpaceId == space && n.Id != root, ct))
                throw new InvalidOperationException("A Space can only be removed after purging its content.");
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.node_closure WHERE \"AncestorId\" = {root} OR \"DescendantId\" = {root}", ct);
            // A policy of its own on the root (SetOverride accepts it) has an FK to the Node: it goes with the Space (the batches already took the ones below).
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.node_versioning_overrides WHERE \"NodeId\" = {root}", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.nodes WHERE \"Id\" = {root}", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.spaces WHERE \"Id\" = {space}", ct);
            // The counter of the Space goes with it (level 4 of 6.4: after the rows it counts).
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = {space}", ct);
        }, ct);
        db.ChangeTracker.Clear();
    }
}
