using System.Text;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0063 against PostgreSQL and the file-system engine (storage.md 6.9): the mark and sweep of Blobs with a grace period, the stray objects of the
/// engine, the abandoned reservations, the deletions a crash left half done, and the overlap with retention and the trash purge.
/// </summary>
public sealed class CollectGarbageIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Start = TreeDriver.Now;

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    private sealed class Sink : IAuditLog, IStorageEventPublisher
    {
        public List<AuditRecord> Records { get; } = [];
        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (Records)
                Records.Add(record);
            return Task.CompletedTask;
        }
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>The file-system engine, but a deletion of the hashes in <see cref="Failing"/> fails once per entry (the engine was down).</summary>
    private sealed class FlakyStore(IBlobStore inner) : IBlobStore
    {
        public HashSet<string> Failing { get; } = [];
        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => inner.ExistsAsync(hash, ct);
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => inner.PutAsync(hash, content, size, ct);
        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) => inner.OpenReadAsync(hash, range, ct);
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
        public Task DeleteAsync(BlobHash hash, CancellationToken ct)
        {
            if (Failing.Remove(hash.Value))
                throw new IOException("engine down");
            return inner.DeleteAsync(hash, ct);
        }
    }

    private sealed class Env(StorageTestDatabase db, MovingClock clock, FlakyStore store, Sink sink, string root) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public MovingClock Clock { get; } = clock;
        public FlakyStore Store { get; } = store;
        public Sink Sink { get; } = sink;

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        public async Task<GarbageCollectionResult> CollectAsync()
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None);
        }

        public Task<string> StateAsync(BlobHash hash) =>
            Db.ScalarAsync<string>($"SELECT coalesce((SELECT \"State\" FROM storage.blobs WHERE \"Hash\" = '{hash.Value}'), 'none')");

        public Task<bool> ObjectExistsAsync(BlobHash hash) => Store.ExistsAsync(hash, CancellationToken.None);

        public Task<int> ExecAsync(string sql) => Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");
    }

    private async Task<Env> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "gc-" + Guid.NewGuid().ToString("N"));
        var clock = new MovingClock(Start);
        var store = new FlakyStore(new FileSystemBlobStore(root));
        var sink = new Sink();
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
        });
        return new Env(db, clock, store, sink, root);
    }

    private static BlobHash HashOf(int n) => new((0xC0DE000 + n).ToString("x").PadLeft(64, '0'));

    /// <summary>A Blob the way the writer leaves it: reserved, uploaded and confirmed (<c>Present</c>, object in the engine).</summary>
    private static async Task PresentAsync(Env env, BlobHash hash, DateTimeOffset? at = null)
    {
        var when = at ?? env.Clock.Now;
        await env.Store.PutAsync(hash, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
        await using var scope = env.Db.Scope();
        var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
        await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            await index.ReserveAsync(hash, 10, when, ct);
            await index.ConfirmAsync(hash, when, ct);
            return 0;
        }, CancellationToken.None);
    }

    private static async Task ReferenceAsync(Env env, TreeDriver tree, Node file, BlobHash hash, bool current)
    {
        await using var scope = env.Db.Scope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, tree.Owner.Value, tree.Owner);
            var at = env.Clock.Now.AddDays(-400);
            await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                new FileVersion(FileVersionId.New(), file.Id, hash, 10, at, at, by, null, current, current ? null : at), ct);
            return 0;
        }, CancellationToken.None);
    }

    private static async Task<(TreeDriver Tree, Node File)> TreeWithFileAsync(Env env)
    {
        var tree = await new TreeDriver(env.Db).CreateSpaceAsync();
        return (tree, await tree.AddAsync(tree.Root, "doc.txt", NodeKind.File));
    }

    private Task<int> DeleteReferencesAsync(Env env, BlobHash hash) =>
        env.ExecAsync($"DELETE FROM storage.file_versions WHERE \"BlobHash\" = '{hash.Value}'");

    // Escenario: un Blob huerfano se borra pasado el periodo de gracia
    [Fact]
    public async Task An_orphan_is_marked_kept_through_the_grace_period_and_then_deleted_with_its_object()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        var kept = HashOf(1);
        var orphan = HashOf(2);
        await PresentAsync(env, kept);
        await PresentAsync(env, orphan);
        await ReferenceAsync(env, tree, file, kept, current: true);

        var first = await env.CollectAsync();
        Assert.Equal(1, first.Marked);
        Assert.Equal("Present", await env.StateAsync(orphan));

        env.Clock.Now = Start.AddDays(6);
        var inGrace = await env.CollectAsync();
        Assert.Equal(0, inGrace.BlobsDeleted);
        Assert.True(await env.ObjectExistsAsync(orphan));

        env.Clock.Now = Start.AddDays(8);
        var swept = await env.CollectAsync();

        Assert.Equal(1, swept.BlobsDeleted);
        Assert.Equal(10, swept.BytesFreed);
        Assert.Equal("none", await env.StateAsync(orphan));
        Assert.False(await env.ObjectExistsAsync(orphan));
        Assert.Equal("Present", await env.StateAsync(kept));
        Assert.True(await env.ObjectExistsAsync(kept));
        Assert.Contains(env.Sink.Records, r => r.Action == StorageAuditActions.GcCompleted);
    }

    // Escenario: un Blob vuelve a tener una referencia dentro de la gracia
    [Fact]
    public async Task A_Blob_that_is_referenced_again_during_the_grace_is_unmarked_and_kept()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        var hash = HashOf(3);
        await PresentAsync(env, hash);
        await env.CollectAsync();

        await ReferenceAsync(env, tree, file, hash, current: true);
        env.Clock.Now = Start.AddDays(8);
        var result = await env.CollectAsync();

        Assert.Equal(0, result.BlobsDeleted);
        Assert.Equal(1, result.Unmarked);
        Assert.Equal("Present", await env.StateAsync(hash));
        Assert.True(await env.ObjectExistsAsync(hash));
        Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{hash.Value}'"));
    }

    // Escenario: el contador esta mal
    [Fact]
    public async Task A_wrong_RefCount_is_corrected_from_the_Versions_and_never_decides_the_deletion()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        var inflated = HashOf(4);
        var zero = HashOf(5);
        await PresentAsync(env, inflated);
        await PresentAsync(env, zero);
        await ReferenceAsync(env, tree, file, inflated, current: true);
        await ReferenceAsync(env, tree, file, zero, current: false);
        await env.ExecAsync($"UPDATE storage.blobs SET \"RefCount\" = 9 WHERE \"Hash\" = '{inflated.Value}'");
        await env.ExecAsync($"UPDATE storage.blobs SET \"RefCount\" = 0 WHERE \"Hash\" = '{zero.Value}'");

        var result = await env.CollectAsync();
        env.Clock.Now = Start.AddDays(8);
        var later = await env.CollectAsync();

        Assert.Equal(2, result.Drift);
        Assert.Equal(0, later.BlobsDeleted);
        Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{inflated.Value}'"));
        Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{zero.Value}'"));
        Assert.True(await env.ObjectExistsAsync(zero));
    }

    // Escenario: un objeto del motor sin fila en el indice
    [Fact]
    public async Task A_stray_object_is_noted_and_deleted_after_the_grace()
    {
        await using var env = await CreateAsync();
        var stray = HashOf(6);
        await env.Store.PutAsync(stray, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);

        var first = await env.CollectAsync();
        Assert.Equal(1, first.StraysNoted);
        Assert.True(await env.ObjectExistsAsync(stray));
        Assert.Equal(1, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.stray_objects"));

        env.Clock.Now = Start.AddDays(8);
        var second = await env.CollectAsync();

        Assert.Equal(1, second.StraysDeleted);
        Assert.False(await env.ObjectExistsAsync(stray));
        Assert.Equal(0, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.stray_objects"));
        Assert.Equal("none", await env.StateAsync(stray));
    }

    // Escenario: el objeto sin fila se reserva a tiempo
    [Fact]
    public async Task A_stray_object_that_gets_a_reservation_in_time_is_not_deleted()
    {
        await using var env = await CreateAsync();
        var hash = HashOf(7);
        await env.Store.PutAsync(hash, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
        await env.CollectAsync();

        env.Clock.Now = Start.AddDays(3);
        await using (var scope = env.Db.Scope())
        {
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                Assert.Equal(BlobReservation.Reserved, await index.ReserveAsync(hash, 10, env.Clock.Now, ct));
                await index.ConfirmAsync(hash, env.Clock.Now, ct);
                return 0;
            }, CancellationToken.None);
        }

        env.Clock.Now = Start.AddDays(8);
        var result = await env.CollectAsync();

        Assert.Equal(0, result.StraysDeleted);
        Assert.True(await env.ObjectExistsAsync(hash));
        Assert.Equal("Present", await env.StateAsync(hash));
        Assert.Equal(0, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.stray_objects"));
    }

    // Escenario: el motor falla al borrar
    [Fact]
    public async Task An_engine_failure_leaves_the_row_Deleting_and_the_next_pass_finishes_it_and_the_hash_can_be_reserved_afterwards()
    {
        await using var env = await CreateAsync();
        var hash = HashOf(8);
        await PresentAsync(env, hash);
        await env.CollectAsync();
        env.Store.Failing.Add(hash.Value);

        env.Clock.Now = Start.AddDays(8);
        var failed = await env.CollectAsync();

        Assert.Equal(1, failed.Failed);
        Assert.NotEmpty(failed.Errors!);
        Assert.Equal("Deleting", await env.StateAsync(hash));
        Assert.True(await env.ObjectExistsAsync(hash));

        await using (var scope = env.Db.Scope())
        {
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            var reservation = await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
                ct => index.ReserveAsync(hash, 10, env.Clock.Now, ct), CancellationToken.None);
            Assert.Equal(BlobReservation.Unavailable, reservation);
        }

        env.Clock.Now = Start.AddDays(8).AddHours(2);
        var resumed = await env.CollectAsync();

        Assert.Equal(1, resumed.ResumedDeletions);
        Assert.Equal("none", await env.StateAsync(hash));
        Assert.False(await env.ObjectExistsAsync(hash));
        await using var after = env.Db.Scope();
        var reserved = await after.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
            ct => after.ServiceProvider.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, env.Clock.Now, ct), CancellationToken.None);
        Assert.Equal(BlobReservation.Reserved, reserved);
    }

    // Escenario: una reserva en curso no se toca; una abandonada se borra y la confirmacion tardia no resucita la fila
    [Fact]
    public async Task A_recent_Pending_reservation_is_untouched_and_an_abandoned_one_is_deleted_so_a_late_Confirm_is_Unavailable()
    {
        await using var env = await CreateAsync();
        var uploading = HashOf(9);
        var abandoned = HashOf(10);
        foreach (var h in new[] { uploading, abandoned })
        {
            await env.Store.PutAsync(h, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
            await using var scope = env.Db.Scope();
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
                ct => index.ReserveAsync(h, 10, env.Clock.Now, ct), CancellationToken.None);
        }
        env.Clock.Now = Start.AddDays(6);
        await using (var scope = env.Db.Scope())
        {
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
                ct => index.ReserveAsync(uploading, 10, env.Clock.Now, ct), CancellationToken.None);
        }

        env.Clock.Now = Start.AddDays(8);
        var result = await env.CollectAsync();

        Assert.Equal(1, result.AbandonedDeleted);
        Assert.Equal("Pending", await env.StateAsync(uploading));
        Assert.True(await env.ObjectExistsAsync(uploading));
        Assert.Equal("none", await env.StateAsync(abandoned));
        Assert.False(await env.ObjectExistsAsync(abandoned));

        await using var late = env.Db.Scope();
        var confirmation = await late.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
            ct => late.ServiceProvider.GetRequiredService<IBlobIndex>().ConfirmAsync(abandoned, env.Clock.Now, ct), CancellationToken.None);
        Assert.Equal(BlobConfirmation.Unavailable, confirmation);
        Assert.Equal("none", await env.StateAsync(abandoned));
    }

    // Escenario: retencion, purga y mark solapados
    [Fact]
    public async Task Retention_trash_purge_and_collect_garbage_overlap_without_errors_and_the_counters_add_up()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        const int versions = 14;
        for (var i = 0; i < versions; i++)
        {
            var hash = HashOf(100 + i);
            await PresentAsync(env, hash);
            var current = i == versions - 1;
            await using var scope = env.Db.Scope();
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, tree.Owner.Value, tree.Owner);
                var at = Start.AddDays(-400 - (versions - i));
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, hash, 10, at, at, by, null, current, current ? null : Start.AddDays(-(versions - i))), ct);
                return 0;
            }, CancellationToken.None);
        }
        var total = 10L * versions;
        await using (var scope = env.Db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await scope.ServiceProvider.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForSpace(tree.Space.Id), total, null, ct);
                await scope.ServiceProvider.GetRequiredService<IUsageCounterStore>().TryAddAsync(UsageScope.ForUser(tree.Owner), total, null, ct);
                return 0;
            }, CancellationToken.None);
        }
        env.Clock.Now = Start.AddDays(8);

        var retention = Task.Run(async () =>
        {
            await using var scope = env.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<RunRetention>().ExecuteAsync(CancellationToken.None);
        });
        var purge = Task.Run(async () =>
        {
            await using var scope = env.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<PurgeTrash>().ExecuteExpiredAsync(CancellationToken.None);
        });
        var gc = Task.Run(env.CollectAsync);
        await Task.WhenAll(retention, purge, gc).WaitAsync(TimeSpan.FromSeconds(60));

        // A second and a third pass (the grace period runs from the mark) leave the index and the engine consistent with the Versions.
        await env.CollectAsync();
        env.Clock.Now = Start.AddDays(20);
        var final = await env.CollectAsync();

        Assert.Equal(0, final.Failed);
        var referenced = await env.Db.ScalarAsync<int>("SELECT count(DISTINCT \"BlobHash\")::int FROM storage.file_versions");
        Assert.Equal(referenced, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.blobs"));
        Assert.Equal(0, await env.Db.ScalarAsync<int>(
            "SELECT count(*)::int FROM storage.file_versions v LEFT JOIN storage.blobs b ON b.\"Hash\" = v.\"BlobHash\" WHERE b.\"State\" IS DISTINCT FROM 'Present'"));
        await foreach (var hash in env.Store.ListAsync(CancellationToken.None))
            Assert.Equal("Present", await env.StateAsync(hash));
        var bytes = await env.Db.ScalarAsync<long>("SELECT coalesce(sum(\"Size\"), 0)::bigint FROM storage.file_versions");
        Assert.Equal(bytes, await env.Db.ScalarAsync<long>(
            $"SELECT coalesce(max(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{tree.Space.Id.Value}'"));
    }
}
