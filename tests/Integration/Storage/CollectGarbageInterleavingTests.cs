using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0064: the interleavings of storage.md 6.9 that the property test also generates, written as deterministic scenarios against PostgreSQL and the
/// file-system engine: sweep against a late PUT, stray object against a reservation, commit against sweep, and a purge of a root another purge finished.
/// </summary>
public sealed class CollectGarbageInterleavingTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class Rig : IAsyncDisposable
    {
        public required StorageTestDatabase Db { get; init; }
        public required CollectGarbageConcurrencyPropertyTests.ShiftingClock Clock { get; init; }
        public required CollectGarbageConcurrencyPropertyTests.ProbeStore Store { get; init; }
        public required string Root { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        public Task<string> StateAsync(BlobHash hash) =>
            Db.ScalarAsync<string>($"SELECT coalesce((SELECT \"State\" FROM storage.blobs WHERE \"Hash\" = '{hash.Value}'), 'none')");

        public async Task<GarbageCollectionResult> CollectAsync()
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None);
        }

        public async Task<T> InTransactionAsync<T>(Func<IBlobIndex, CancellationToken, Task<T>> action)
        {
            await using var scope = Db.Scope();
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(ct => action(index, ct), CancellationToken.None);
        }
    }

    private async Task<Rig> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "gc-il-" + Guid.NewGuid().ToString("N"));
        var clock = new CollectGarbageConcurrencyPropertyTests.ShiftingClock(TreeDriver.Now);
        var store = new CollectGarbageConcurrencyPropertyTests.ProbeStore(new FileSystemBlobStore(root));
        var sink = new CollectGarbageIntegrationTests.Sink();
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new CollectGarbageIntegrationTests.AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<IIdentityQueries>(new CollectGarbageIntegrationTests.NoIdentity());
        }, new TransactionRetrySettings(8, TimeSpan.FromMilliseconds(10)));
        return new Rig { Db = db, Clock = clock, Store = store, Root = root };
    }

    private static (string Sha, byte[] Bytes) Content(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return (Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes);
    }

    private static CurrentPrincipal DevicePrincipal(TreeDriver tree, Guid device) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.Device, device, tree.Owner.Value, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static async Task<BlobStoreResult> StoreAsync(Rig rig, string sha, byte[] bytes)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().StoreBlobAsync(sha, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
    }

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, TreeDriver tree, Guid device, string name, string sha, long size)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().CommitVersionAsync(DevicePrincipal(tree, device),
            new CommitVersionRequest(tree.Root.Id.Value, name, sha, size, TreeDriver.Now, device), CancellationToken.None);
    }

    // Escenario: intercalado sweep contra PUT
    [Fact]
    public async Task A_late_PUT_of_a_Blob_the_sweep_is_deleting_never_makes_it_Present_again()
    {
        await using var rig = await CreateAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var device = Guid.NewGuid();
        var (sha, bytes) = Content("late-writer");
        var hash = new BlobHash(sha);
        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, sha, bytes));
        await rig.CollectAsync(); // marks the orphan
        rig.Clock.Advance(TimeSpan.FromDays(8));

        BlobReservation? duringDeletion = null;
        BlobConfirmation? lateConfirmation = null;
        rig.Store.BeforeDelete = async h =>
        {
            // The sweep has committed Deleting and is about to delete the object: a writer asks for the same hash (Unavailable) and a laggard whose
            // old reservation was collected finishes its PUT.
            duringDeletion = await rig.InTransactionAsync((index, ct) => index.ReserveAsync(h, bytes.Length, rig.Clock.GetUtcNow(), ct));
            await rig.Store.PutAsync(h, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        };
        var swept = await rig.CollectAsync();
        rig.Store.BeforeDelete = null;
        lateConfirmation = await rig.InTransactionAsync((index, ct) => index.ConfirmAsync(hash, rig.Clock.GetUtcNow(), ct, bytes.Length));

        Assert.Equal(1, swept.BlobsDeleted);
        Assert.Equal(BlobReservation.Unavailable, duringDeletion);
        Assert.Equal(BlobConfirmation.Unavailable, lateConfirmation);
        Assert.Equal("none", await rig.StateAsync(hash));
        Assert.IsType<CommitVersionResult.BlobUnavailable>(await CommitAsync(rig, tree, device, "doc.txt", sha, bytes.Length));
        Assert.Equal(0, await rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.file_versions"));

        // Until it is uploaded again.
        await rig.Store.DeleteAsync(hash, CancellationToken.None);
        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, sha, bytes));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, tree, device, "doc.txt", sha, bytes.Length));
    }

    // Escenario: objeto suelto contra reserva
    [Fact]
    public async Task A_stray_entry_older_than_the_grace_does_not_claim_a_hash_whose_reservation_is_Pending_with_its_PUT_done()
    {
        await using var rig = await CreateAsync();
        var (sha, bytes) = Content("stray-vs-reservation");
        var hash = new BlobHash(sha);
        await rig.Store.PutAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        Assert.Equal(1, (await rig.CollectAsync()).StraysNoted);
        rig.Clock.Advance(TimeSpan.FromDays(8));
        // The writer reserves (Pending) after the object was seen as stray; its PUT already finished, its confirmation has not come yet.
        Assert.Equal(BlobReservation.Reserved, await rig.InTransactionAsync((index, ct) => index.ReserveAsync(hash, bytes.Length, rig.Clock.GetUtcNow(), ct)));

        var now = rig.Clock.GetUtcNow();
        var claimed = await rig.InTransactionAsync((index, ct) => index.TryClaimStrayAsync(hash, now - TimeSpan.FromDays(7), now, ct));

        Assert.False(claimed);
        Assert.True(await rig.Store.ExistsAsync(hash, CancellationToken.None));
        Assert.Equal("Pending", await rig.StateAsync(hash));
        Assert.Equal(BlobConfirmation.Confirmed, await rig.InTransactionAsync((index, ct) => index.ConfirmAsync(hash, now, ct, bytes.Length)));
    }

    // Escenario: carrera commit contra sweep (el mark contra el commit ya lo cubre CollectGarbageIntegrationTests)
    [Fact]
    public async Task A_commit_that_deduplicates_an_orphan_past_the_grace_while_the_sweep_runs_either_wins_or_gets_BlobUnavailable_never_a_dangling_Version()
    {
        await using var rig = await CreateAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var device = Guid.NewGuid();
        var committed = 0;
        var unavailable = 0;
        for (var round = 0; round < 12; round++)
        {
            var (sha, bytes) = Content($"race-{round}");
            var hash = new BlobHash(sha);
            Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, sha, bytes));
            await rig.CollectAsync(); // marks it
            rig.Clock.Advance(TimeSpan.FromDays(8));

            var commit = Task.Run(() => CommitAsync(rig, tree, device, $"f{round}.txt", sha, bytes.Length));
            var sweep = Task.Run(rig.CollectAsync);
            var result = await commit.WaitAsync(TimeSpan.FromSeconds(60));
            var gc = await sweep.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(0, gc.Failed);

            switch (result)
            {
                case CommitVersionResult.Created:
                    committed++;
                    Assert.Equal("Present", await rig.StateAsync(hash));
                    Assert.True(await rig.Store.ExistsAsync(hash, CancellationToken.None));
                    break;
                case CommitVersionResult.BlobUnavailable:
                    unavailable++;
                    Assert.Equal("none", await rig.StateAsync(hash));
                    Assert.Equal(0, await rig.Db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.file_versions WHERE \"BlobHash\" = '{sha}'"));
                    break;
                default:
                    Assert.Fail($"unexpected {result}");
                    break;
            }
        }
        Assert.Equal(12, committed + unavailable);
        Assert.Equal(0, await rig.Db.ScalarAsync<int>(
            "SELECT count(*)::int FROM storage.file_versions v LEFT JOIN storage.blobs b ON b.\"Hash\" = v.\"BlobHash\" WHERE b.\"State\" IS DISTINCT FROM 'Present'"));
    }

    // Hallazgo de 0064: dos purgas del mismo vencido (p. ej. el trabajo y una purga manual) y una termina la raiz entre la lectura y el lote de la otra.
    [Fact]
    public async Task A_purge_batch_of_a_root_that_another_purge_already_deleted_reports_it_gone_instead_of_failing()
    {
        await using var rig = await CreateAsync();
        await using var scope = rig.Db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();

        var result = await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
            ct => nodes.PurgeTrashedSubtreeAsync(NodeId.New(), 500, ct), CancellationToken.None);

        Assert.True(result.RootGone);
        Assert.False(result.RootDeleted);
        Assert.Empty(result.Versions);
    }
}
