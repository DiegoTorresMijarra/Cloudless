using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0045: Versions, Blob index, overrides and usage counters in PostgreSQL.</summary>
public sealed class StorageVersionsPersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Now = TreeDriver.Now;

    private static BlobHash Hash(int n) => new(n.ToString("x").PadLeft(64, '0'));

    private static PrincipalRef By(UserId user) => new(PrincipalType.User, user.Value, user);

    private static FileVersion Version(Node file, BlobHash hash, UserId user, long size = 10, bool current = false, DateTimeOffset? mtime = null) =>
        new(FileVersionId.New(), file.Id, hash, size, mtime ?? Now, Now, By(user), null, current);

    private static async Task<T> InUnitAsync<T>(StorageTestDatabase db, Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>()
            .ExecuteAsync(ct => work(scope.ServiceProvider, ct), CancellationToken.None);
    }

    private static Task<BlobReservation> ReserveAsync(StorageTestDatabase db, BlobHash hash, DateTimeOffset? at = null) =>
        InUnitAsync(db, (sp, ct) => sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, at ?? Now, ct));

    private static Task<BlobConfirmation> ConfirmAsync(StorageTestDatabase db, BlobHash hash) =>
        InUnitAsync(db, (sp, ct) => sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, Now, ct));

    private static async Task<(StorageTestDatabase Db, TreeDriver Tree, Node File)> FileAsync(StorageDatabaseFixture fixture)
    {
        var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "file.txt", NodeKind.File);
        return (db, tree, file);
    }

    // Escenario: una sola Versión actual por Archivo
    [Fact]
    public async Task A_second_current_Version_of_the_same_File_is_rejected_by_the_database()
    {
        var (db, tree, file) = await FileAsync(fixture);
        await using var _ = db;
        await ReserveAsync(db, Hash(1));
        await ConfirmAsync(db, Hash(1));
        await using var scope = db.Scope();
        var versions = scope.ServiceProvider.GetRequiredService<IFileVersionRepository>();
        await versions.AddAsync(Version(file, Hash(1), tree.Owner, current: true), CancellationToken.None);

        var ex = await Assert.ThrowsAsync<StorageUniqueViolationException>(() =>
            versions.AddAsync(Version(file, Hash(1), tree.Owner, current: true), CancellationToken.None));

        Assert.Equal(StorageDbContext.CurrentVersionIndex, ex.Constraint);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.file_versions"));
    }

    [Fact]
    public async Task The_current_Versions_of_several_Nodes_are_read_in_one_batch()
    {
        var (db, tree, file) = await FileAsync(fixture);
        await using var _ = db;
        var other = await tree.AddAsync(tree.Root, "other.txt", NodeKind.File);
        var superseded = await tree.AddAsync(tree.Root, "superseded.txt", NodeKind.File);
        var folder = await tree.AddAsync(tree.Root, "folder");
        await ReserveAsync(db, Hash(1));
        await ConfirmAsync(db, Hash(1));
        await using var scope = db.Scope();
        var versions = scope.ServiceProvider.GetRequiredService<IFileVersionRepository>();
        var first = Version(file, Hash(1), tree.Owner, current: true);
        var second = Version(other, Hash(1), tree.Owner, current: true);
        await versions.AddAsync(first, CancellationToken.None);
        await versions.AddAsync(Version(file, Hash(1), tree.Owner, mtime: Now.AddDays(-2)), CancellationToken.None);
        await versions.AddAsync(second, CancellationToken.None);
        await versions.AddAsync(Version(superseded, Hash(1), tree.Owner), CancellationToken.None);

        Assert.Empty(await versions.GetCurrentManyAsync([], CancellationToken.None));
        var current = await versions.GetCurrentManyAsync([file.Id, other.Id, superseded.Id, folder.Id, tree.Root.Id], CancellationToken.None);

        Assert.Equal(2, current.Count);
        Assert.Equal(first.Id, current[file.Id].Id);
        Assert.Equal(second.Id, current[other.Id].Id);
    }

    [Fact]
    public async Task Versions_are_listed_newest_first_and_the_current_one_is_found()
    {
        var (db, tree, file) = await FileAsync(fixture);
        await using var _ = db;
        await ReserveAsync(db, Hash(1));
        await ConfirmAsync(db, Hash(1));
        await using var scope = db.Scope();
        var versions = scope.ServiceProvider.GetRequiredService<IFileVersionRepository>();
        var old = Version(file, Hash(1), tree.Owner, mtime: Now.AddDays(-2));
        var current = Version(file, Hash(1), tree.Owner, current: true, mtime: Now);
        await versions.AddAsync(old, CancellationToken.None);
        await versions.AddAsync(current, CancellationToken.None);

        Assert.Equal([current.Id, old.Id], (await versions.ListAsync(file.Id, CancellationToken.None)).Select(v => v.Id));
        Assert.Equal(current.Id, (await versions.GetCurrentAsync(file.Id, CancellationToken.None))!.Id);

        await versions.UpdateAsync(current with { IsCurrent = false, SupersededAt = Now }, CancellationToken.None);
        Assert.Null(await versions.GetCurrentAsync(file.Id, CancellationToken.None));
        await versions.DeleteAsync(old.Id, CancellationToken.None);
        Assert.Single(await versions.ListAsync(file.Id, CancellationToken.None));
    }

    // ---- Blob index -----------------------------------------------------------------------------------------------------------

    // Escenario: reservar un Blob que ya existe
    [Fact]
    public async Task Reserving_a_Present_Blob_answers_AlreadyPresent_and_adds_no_row()
    {
        await using var db = await fixture.CreateAsync();
        Assert.Equal(BlobReservation.Reserved, await ReserveAsync(db, Hash(1)));
        Assert.Equal(BlobConfirmation.Confirmed, await ConfirmAsync(db, Hash(1)));

        Assert.Equal(BlobReservation.AlreadyPresent, await ReserveAsync(db, Hash(1)));

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.blobs"));
    }

    // Escenario: reservar un Blob en borrado
    [Fact]
    public async Task Reserving_a_Deleting_Blob_is_Unavailable()
    {
        await using var db = await fixture.CreateAsync();
        await ReserveAsync(db, Hash(2));
        await ConfirmAsync(db, Hash(2));
        await db.ScalarAsync<long>($"WITH u AS (UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() RETURNING 1) SELECT count(*) FROM u");

        Assert.Equal(BlobReservation.Unavailable, await ReserveAsync(db, Hash(2)));
    }

    // Escenario: reserva y confirmación
    [Fact]
    public async Task Reserve_then_confirm_turns_Pending_into_Present()
    {
        await using var db = await fixture.CreateAsync();
        Assert.Equal(BlobReservation.Reserved, await ReserveAsync(db, Hash(3)));
        Assert.Equal("Pending", await db.ScalarAsync<string>("SELECT \"State\" FROM storage.blobs"));

        Assert.Equal(BlobConfirmation.Confirmed, await ConfirmAsync(db, Hash(3)));

        Assert.Equal("Present", await db.ScalarAsync<string>("SELECT \"State\" FROM storage.blobs"));
        Assert.NotNull(await db.ScalarAsync<DateTime?>("SELECT \"StoredAt\" FROM storage.blobs"));
    }

    // Escenario: confirmar sin reserva o con el Blob en borrado
    [Fact]
    public async Task Confirming_without_a_reservation_or_on_a_Deleting_Blob_is_Unavailable_and_inserts_nothing()
    {
        await using var db = await fixture.CreateAsync();
        Assert.Equal(BlobConfirmation.Unavailable, await ConfirmAsync(db, Hash(4)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.blobs"));

        await ReserveAsync(db, Hash(5));
        await db.ScalarAsync<long>("WITH u AS (UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() RETURNING 1) SELECT count(*) FROM u");
        Assert.Equal(BlobConfirmation.Unavailable, await ConfirmAsync(db, Hash(5)));
        Assert.Equal("Deleting", await db.ScalarAsync<string>("SELECT \"State\" FROM storage.blobs"));
    }

    // Escenario: reservar un Blob huérfano lo rescata
    [Fact]
    public async Task Reserving_an_orphaned_Present_Blob_clears_OrphanedAt()
    {
        await using var db = await fixture.CreateAsync();
        await ReserveAsync(db, Hash(6));
        await ConfirmAsync(db, Hash(6));
        await db.ScalarAsync<long>("WITH u AS (UPDATE storage.blobs SET \"OrphanedAt\" = now() - interval '8 days' RETURNING 1) SELECT count(*) FROM u");

        Assert.Equal(BlobReservation.AlreadyPresent, await ReserveAsync(db, Hash(6)));

        Assert.True(await db.ScalarAsync<bool>("SELECT \"OrphanedAt\" IS NULL FROM storage.blobs"));
    }

    [Fact]
    public async Task References_are_counted_and_never_go_below_zero()
    {
        await using var db = await fixture.CreateAsync();
        var hash = Hash(7);
        await ReserveAsync(db, hash);
        await ConfirmAsync(db, hash);
        await InUnitAsync(db, async (sp, ct) =>
        {
            var blobs = sp.GetRequiredService<IBlobIndex>();
            await blobs.AddReferenceAsync(hash, ct);
            await blobs.AddReferenceAsync(hash, ct);
            await blobs.RemoveReferenceAsync(hash, ct);
            await blobs.RemoveReferenceAsync(hash, ct);
            await blobs.RemoveReferenceAsync(hash, ct);
            return 0;
        });

        Assert.Equal(0L, (await InUnitAsync(db, (sp, ct) => sp.GetRequiredService<IBlobIndex>().GetAsync(hash, ct)))!.RefCount);
    }

    [Fact]
    public async Task LockMany_locks_in_ascending_hash_order()
    {
        await using var db = await fixture.CreateAsync();
        foreach (var n in new[] { 30, 10, 20 }) await ReserveAsync(db, Hash(n));
        var order = new List<string>();
        db.Hook.OnLock = (point, key, _) =>
        {
            if (point == StorageLockPoints.Blob) order.Add(key);
            return Task.CompletedTask;
        };

        await InUnitAsync(db, (sp, ct) => sp.GetRequiredService<IBlobIndex>().LockManyAsync([Hash(30), Hash(10), Hash(20)], ct));

        Assert.Equal([Hash(10).Value, Hash(20).Value, Hash(30).Value], order);
    }

    // ---- overrides ------------------------------------------------------------------------------------------------------------

    // Escenario: la anulación más cercana gana
    [Fact]
    public async Task The_nearest_override_of_the_ancestors_wins()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");
        var c = await tree.AddAsync(b, "C");
        await using var scope = db.Scope();
        var overrides = scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>();
        Assert.Null(await overrides.FindNearestAsync(c.Id, CancellationToken.None));
        await overrides.SetAsync(new NodeVersioningOverride(a.Id, VersioningPolicy.Create(true, 5, null), Now, By(tree.Owner)), CancellationToken.None);
        await overrides.SetAsync(new NodeVersioningOverride(b.Id, VersioningPolicy.Create(true, 2, 30), Now, By(tree.Owner)), CancellationToken.None);

        var nearest = await overrides.FindNearestAsync(c.Id, CancellationToken.None);

        Assert.Equal(2, nearest!.MaxVersions);
        var origin = await overrides.FindNearestOverrideAsync(c.Id, CancellationToken.None);
        Assert.Equal((b.Id, 2), (origin!.NodeId, origin.Policy.MaxVersions)); // the Node it comes from
        Assert.Equal(b.Id, (await overrides.FindNearestOverrideAsync(b.Id, CancellationToken.None))!.NodeId); // a Node with its own override is its own nearest
        // Setting again replaces it; removing it falls back to the ancestor.
        await overrides.SetAsync(new NodeVersioningOverride(b.Id, VersioningPolicy.Create(false, null, null), Now, By(tree.Owner)), CancellationToken.None);
        Assert.False((await overrides.FindNearestAsync(c.Id, CancellationToken.None))!.Enabled);
        await overrides.RemoveAsync(b.Id, CancellationToken.None);
        Assert.Equal(5, (await overrides.FindNearestAsync(c.Id, CancellationToken.None))!.MaxVersions);
    }

    // ---- counters -------------------------------------------------------------------------------------------------------------

    // Escenario: cuota con escrituras concurrentes
    [Fact]
    public async Task Twenty_concurrent_additions_of_10_bytes_against_a_quota_of_100_let_exactly_10_through()
    {
        await using var db = await fixture.CreateAsync();
        var scope = UsageScope.ForSpace(SpaceId.New());

        var changes = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var s = db.Scope();
            return await s.ServiceProvider.GetRequiredService<IUsageCounterStore>().TryAddAsync(scope, 10, 100, CancellationToken.None);
        }));

        Assert.Equal(10, changes.Count(c => !c.Exceeded));
        Assert.Equal(10, changes.Count(c => c.Exceeded));
        await using var read = db.Scope();
        Assert.Equal(100, (await read.ServiceProvider.GetRequiredService<IUsageCounterStore>().GetAsync(scope, CancellationToken.None)).UsedBytes);
    }

    [Fact]
    public async Task Subtract_never_goes_below_zero_and_a_missing_counter_reads_as_zero()
    {
        await using var db = await fixture.CreateAsync();
        var scope = UsageScope.ForUser(new UserId(Guid.NewGuid()));
        await using var s = db.Scope();
        var counters = s.ServiceProvider.GetRequiredService<IUsageCounterStore>();
        Assert.Equal(0, (await counters.GetAsync(scope, CancellationToken.None)).UsedBytes);

        await counters.TryAddAsync(scope, 30, null, CancellationToken.None);
        var change = await counters.SubtractAsync(scope, 50, CancellationToken.None);

        Assert.Equal((30, 0), (change.BeforeBytes, change.AfterBytes));
        await counters.SetWarnedAsync(scope, 80, CancellationToken.None);
        Assert.Equal(80, (await counters.GetAsync(scope, CancellationToken.None)).WarnedThreshold);
    }

    // Escenario: el aviso del 100 % se publica una sola vez
    [Fact]
    public async Task Two_concurrent_warnings_of_100_percent_change_the_row_exactly_once()
    {
        await using var db = await fixture.CreateAsync();
        var scope = UsageScope.ForSpace(SpaceId.New());

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var s = db.Scope();
            return await s.ServiceProvider.GetRequiredService<IUsageCounterStore>().SetWarnedAsync(scope, 100, CancellationToken.None);
        }));

        Assert.Single(results, r => r);
        await using var again = db.Scope();
        Assert.False(await again.ServiceProvider.GetRequiredService<IUsageCounterStore>().SetWarnedAsync(scope, 100, CancellationToken.None));
    }

    // The two writers overlap: the second UPDATE waits for the row lock of the first one and must see its result (a read followed by a write would not).
    [Fact]
    public async Task A_warning_of_100_percent_written_while_another_transaction_holds_the_row_is_not_reported_twice()
    {
        await using var db = await fixture.CreateAsync();
        var scope = UsageScope.ForSpace(SpaceId.New());
        var firstWrote = new TaskCompletionSource();
        var release = new TaskCompletionSource();

        var first = Task.Run(async () =>
        {
            await using var s = db.Scope();
            return await s.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async token =>
            {
                var changed = await s.ServiceProvider.GetRequiredService<IUsageCounterStore>().SetWarnedAsync(scope, 100, token);
                firstWrote.SetResult();
                await release.Task;
                return changed;
            }, CancellationToken.None);
        });
        await firstWrote.Task;
        var second = Task.Run(async () =>
        {
            await using var s = db.Scope();
            return await s.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(token =>
                s.ServiceProvider.GetRequiredService<IUsageCounterStore>().SetWarnedAsync(scope, 100, token), CancellationToken.None);
        });

        await Task.Delay(500);
        Assert.False(second.IsCompleted, "the second UPDATE must wait for the row of the first transaction");
        release.SetResult();

        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    // Escenario: recálculo que corrige la deriva
    [Fact]
    public async Task Recompute_corrects_the_drift_from_the_sum_of_Version_sizes()
    {
        var (db, tree, file) = await FileAsync(fixture);
        await using var _ = db;
        await ReserveAsync(db, Hash(1));
        await ConfirmAsync(db, Hash(1));
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>()
            .AddAsync(Version(file, Hash(1), tree.Owner, size: 70, current: true), CancellationToken.None);
        var counters = scope.ServiceProvider.GetRequiredService<IUsageCounterStore>();
        var space = UsageScope.ForSpace(tree.Space.Id);
        await counters.TryAddAsync(space, 50, null, CancellationToken.None);

        var drift = await counters.RecomputeAsync(space, CancellationToken.None);

        Assert.Equal(20, drift);
        Assert.Equal(70, (await counters.GetAsync(space, CancellationToken.None)).UsedBytes);
        Assert.Equal(70, await counters.RecomputeAsync(UsageScope.ForUser(tree.Owner), CancellationToken.None));
    }

    // ---- quotas and purge -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_user_quota_is_set_replaced_and_removed()
    {
        await using var db = await fixture.CreateAsync();
        var user = new UserId(Guid.NewGuid());
        await using var s = db.Scope();
        var quotas = s.ServiceProvider.GetRequiredService<IUserQuotaRepository>();
        Assert.Null(await quotas.GetAsync(user, CancellationToken.None));

        await quotas.SetAsync(new UserQuota(user, 100), CancellationToken.None);
        await quotas.SetAsync(new UserQuota(user, null), CancellationToken.None);
        Assert.Null((await quotas.GetAsync(user, CancellationToken.None))!.QuotaBytes);

        await quotas.RemoveAsync(user, CancellationToken.None);
        Assert.Null(await quotas.GetAsync(user, CancellationToken.None));
    }

    [Fact]
    public async Task Purging_a_Node_returns_and_deletes_its_Versions_and_override()
    {
        var (db, tree, file) = await FileAsync(fixture);
        await using var _ = db;
        await ReserveAsync(db, Hash(1));
        await ConfirmAsync(db, Hash(1));
        await using (var scope = db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>()
                .AddAsync(Version(file, Hash(1), tree.Owner, size: 42, current: true), CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>()
                .SetAsync(new NodeVersioningOverride(file.Id, VersioningPolicy.Create(true, 1, null), Now, By(tree.Owner)), CancellationToken.None);
        }
        await tree.TrashAsync(file);

        var result = await InUnitAsync(db, (sp, ct) => sp.GetRequiredService<INodeRepository>().PurgeTrashedSubtreeAsync(file.Id, 100, ct));

        var purged = Assert.Single(result.Versions);
        Assert.Equal((42L, tree.Owner), (purged.Size, purged.UploadedByUserId));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.file_versions"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.node_versioning_overrides"));
    }
}
