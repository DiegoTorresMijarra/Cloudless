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
using DeviceCloud.Storage.Infrastructure.Persistence;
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

    internal sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    internal sealed class Sink : IAuditLog, IStorageEventPublisher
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

    /// <summary>RecomputeUsage only asks Identity for users these tests never manage.</summary>
    internal sealed class NoIdentity : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Task.FromResult<IdentityUserSummary?>(null);
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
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
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<IIdentityQueries>(new NoIdentity());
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

        // A writer reserves the hash just before the sweep of day 8: the row is Pending (the upload is still going on), not Present.
        env.Clock.Now = Start.AddDays(7).AddHours(23);
        await using (var scope = env.Db.Scope())
        {
            var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
                ct => index.ReserveAsync(hash, 10, env.Clock.Now, ct), CancellationToken.None);
        }

        env.Clock.Now = Start.AddDays(8);
        var result = await env.CollectAsync();

        Assert.Equal(0, result.StraysDeleted);
        Assert.Equal(0, result.AbandonedDeleted);
        Assert.True(await env.ObjectExistsAsync(hash));
        Assert.Equal("Pending", await env.StateAsync(hash));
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
        Assert.Equal(0, result.StraysNoted);
        Assert.True(await NotMarkedAsync(env, uploading));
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
    public async Task Retention_trash_purge_and_collect_garbage_cross_on_shared_Blobs_without_failures_or_drift()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        var trashed = await tree.AddAsync(tree.Root, "Old", NodeKind.Folder);
        var inTrash = await tree.AddAsync(trashed, "old.txt", NodeKind.File);

        // The retention candidates (14 Versions of doc.txt, the last one current) and an expired trash subtree whose Versions share the first 7 Blobs with them.
        const int versions = 14;
        const int shared = 7;
        for (var i = 0; i < versions; i++)
        {
            var hash = HashOf(100 + i);
            await PresentAsync(env, hash);
            await AddVersionAsync(env, tree, file, hash, i == versions - 1, Start.AddDays(-400 - (versions - i)), i == versions - 1 ? null : Start.AddDays(-(versions - i)));
        }
        for (var i = 0; i < shared; i++)
            await AddVersionAsync(env, tree, inTrash, HashOf(100 + i), i == shared - 1, Start.AddDays(-500 - i), i == shared - 1 ? null : Start.AddDays(-450 + i));
        var onlyTrash = HashOf(200);
        await PresentAsync(env, onlyTrash);
        await AddVersionAsync(env, tree, inTrash, onlyTrash, false, Start.AddDays(-600), Start.AddDays(-550));

        await tree.TrashWithUseCaseAsync(trashed);
        await env.ExecAsync($"UPDATE storage.nodes SET \"TrashedAt\" = '{Sql(Start.AddDays(-400))}' WHERE \"Id\" = '{trashed.Id.Value}'");
        var total = await env.Db.ScalarAsync<long>("SELECT coalesce(sum(\"Size\"), 0)::bigint FROM storage.file_versions");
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

        // Force the crossing: the first transaction that locks a set of Blobs (retention or purge dropping references, or the mark) is held there while the
        // other two start and queue behind its row locks (taken in hash order, storage.md 6.4).
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = 0;
        env.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Blobs && Interlocked.Exchange(ref paused, 1) == 0)
            {
                held.TrySetResult();
                await release.Task;
            }
        };
        var retention = Task.Run(async () =>
        {
            await using var scope = env.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<RunRetention>().ExecuteAsync(CancellationToken.None);
        });
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var purge = Task.Run(async () =>
        {
            await using var scope = env.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<PurgeTrash>().ExecuteExpiredAsync(CancellationToken.None);
        });
        var gc = Task.Run(env.CollectAsync);
        await Task.Delay(1500);
        Assert.False(purge.IsCompleted && gc.IsCompleted); // at least one of them is queued behind the held rows
        release.TrySetResult();
        await Task.WhenAll(retention, purge, gc).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True((await retention).VersionsPurged > 0);
        Assert.Equal(1, (await purge).RootsPurged);
        Assert.Equal(0, (await retention).FailedBatches);
        Assert.Equal(0, (await purge).FailedRoots);
        Assert.Equal(0, (await gc).Failed);
        // The grace period runs from the mark: a second and a third pass leave the index and the engine consistent with the Versions.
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
        Assert.Equal("none", await env.StateAsync(onlyTrash));
        Assert.Equal(0, await env.Db.ScalarAsync<int>(
            "SELECT count(*)::int FROM storage.blobs b WHERE b.\"RefCount\" <> (SELECT count(*) FROM storage.file_versions v WHERE v.\"BlobHash\" = b.\"Hash\")"));
        await using var recompute = env.Db.Scope();
        var drift = await recompute.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Quota.StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);
        Assert.Equal(0, drift.Corrected);
        Assert.Equal(0, drift.Failed);
    }

    private static async Task AddVersionAsync(Env env, TreeDriver tree, Node file, BlobHash hash, bool current, DateTimeOffset at, DateTimeOffset? supersededAt)
    {
        await using var scope = env.Db.Scope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, tree.Owner.Value, tree.Owner);
            await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                new FileVersion(FileVersionId.New(), file.Id, hash, 10, at, at, by, null, current, supersededAt), ct);
            await sp.GetRequiredService<IBlobIndex>().AddReferenceAsync(hash, ct);
            return 0;
        }, CancellationToken.None);
    }

    // Escenario: caida entre Deleting y CompleteDelete por las rutas de reserva abandonada y de objeto suelto
    [Fact]
    public async Task A_crash_while_deleting_an_abandoned_reservation_or_a_stray_object_is_resumed_by_a_later_pass()
    {
        await using var env = await CreateAsync();
        var abandoned = HashOf(40);
        var stray = HashOf(41);
        await env.Store.PutAsync(abandoned, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
        await InTransactionAsync(env, (index, ct) => index.ReserveAsync(abandoned, 10, Start, ct));
        await env.Store.PutAsync(stray, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
        Assert.Equal(1, (await env.CollectAsync()).StraysNoted);
        env.Store.Failing.Add(abandoned.Value);
        env.Store.Failing.Add(stray.Value);

        env.Clock.Now = Start.AddDays(8);
        var crashed = await env.CollectAsync();

        Assert.Equal(2, crashed.Failed);
        Assert.Equal("Deleting", await env.StateAsync(abandoned));
        Assert.Equal("Deleting", await env.StateAsync(stray));
        env.Clock.Now = Start.AddDays(8).AddHours(2);
        var resumed = await env.CollectAsync();

        Assert.Equal(2, resumed.ResumedDeletions);
        Assert.Equal("none", await env.StateAsync(abandoned));
        Assert.Equal("none", await env.StateAsync(stray));
        Assert.False(await env.ObjectExistsAsync(abandoned));
        Assert.False(await env.ObjectExistsAsync(stray));
    }

    // ---- adapter tests against PostgreSQL: each one pins a rule of the data (review of 0063) ----

    private static string Sql(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture) + "+00";

    private static async Task<T> InTransactionAsync<T>(Env env, Func<IBlobIndex, CancellationToken, Task<T>> action)
    {
        await using var scope = env.Db.Scope();
        var index = scope.ServiceProvider.GetRequiredService<IBlobIndex>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(ct => action(index, ct), CancellationToken.None);
    }

    private static Task<bool> NotMarkedAsync(Env env, BlobHash hash) =>
        env.Db.ScalarAsync<bool>($"SELECT \"OrphanedAt\" IS NULL FROM storage.blobs WHERE \"Hash\" = '{hash.Value}'");

    [Fact]
    public async Task TryBeginDelete_counts_again_under_the_lock_a_Version_added_after_the_mark_and_unmarks_the_Blob()
    {
        await using var env = await CreateAsync();
        var (tree, file) = await TreeWithFileAsync(env);
        var hash = HashOf(30);
        await PresentAsync(env, hash);
        await env.ExecAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = '{Sql(Start.AddDays(-8))}' WHERE \"Hash\" = '{hash.Value}'");
        await ReferenceAsync(env, tree, file, hash, current: true); // RefCount stays 0: only the Versions count

        var began = await InTransactionAsync(env, (index, ct) => index.TryBeginDeleteAsync(hash, Start.AddDays(-7), Start, ct));

        Assert.False(began);
        Assert.Equal("Present", await env.StateAsync(hash));
        Assert.True(await NotMarkedAsync(env, hash));
        Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{hash.Value}'"));
        Assert.True(await env.ObjectExistsAsync(hash));
    }

    [Fact]
    public async Task TryBeginDelete_refuses_a_Blob_whose_mark_was_cleared_by_a_reservation()
    {
        await using var env = await CreateAsync();
        var hash = HashOf(31);
        await PresentAsync(env, hash);
        await env.ExecAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = '{Sql(Start.AddDays(-8))}' WHERE \"Hash\" = '{hash.Value}'");
        var reservation = await InTransactionAsync(env, (index, ct) => index.ReserveAsync(hash, 10, Start, ct));
        Assert.Equal(BlobReservation.AlreadyPresent, reservation);

        var began = await InTransactionAsync(env, (index, ct) => index.TryBeginDeleteAsync(hash, Start.AddDays(-7), Start, ct));

        Assert.False(began);
        Assert.Equal("Present", await env.StateAsync(hash));
        Assert.True(await NotMarkedAsync(env, hash));
    }

    [Fact]
    public async Task TryBeginDeleteAbandoned_never_touches_a_Present_row_even_if_its_reservation_is_old()
    {
        await using var env = await CreateAsync();
        var hash = HashOf(32);
        await PresentAsync(env, hash, at: Start.AddDays(-30)); // reserved and confirmed a month ago: the late Confirm that crossed the sweep

        var began = await InTransactionAsync(env, (index, ct) => index.TryBeginDeleteAbandonedAsync(hash, Start.AddDays(-7), Start, ct));

        Assert.False(began);
        Assert.Equal("Present", await env.StateAsync(hash));
        Assert.True(await env.ObjectExistsAsync(hash));
    }

    [Fact]
    public async Task A_Pending_reservation_with_its_object_is_neither_a_stray_nor_marked()
    {
        await using var env = await CreateAsync();
        var hash = HashOf(33);
        await env.Store.PutAsync(hash, new MemoryStream(Encoding.UTF8.GetBytes("0123456789")), 10, CancellationToken.None);
        Assert.Equal(BlobReservation.Reserved, await InTransactionAsync(env, (index, ct) => index.ReserveAsync(hash, 10, Start, ct)));

        var noted = await InTransactionAsync(env, (index, ct) => index.RecordStraysAsync([hash], Start, ct));
        var result = await env.CollectAsync();

        Assert.Equal(0, noted);
        Assert.Equal(0, result.StraysNoted);
        Assert.Equal(0, result.Marked);
        Assert.Equal(0, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.stray_objects"));
        Assert.Equal("Pending", await env.StateAsync(hash));
        Assert.True(await NotMarkedAsync(env, hash));
    }

    [Fact]
    public async Task A_stalled_deletion_is_resumed_only_after_BlobGcResumeAfter()
    {
        await using var env = await CreateAsync();
        var recent = HashOf(34);
        var old = HashOf(35);
        foreach (var (hash, age) in new[] { (recent, TimeSpan.FromMinutes(30)), (old, TimeSpan.FromHours(2)) })
        {
            await PresentAsync(env, hash);
            await env.ExecAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = '{Sql(Start - age)}' WHERE \"Hash\" = '{hash.Value}'");
        }

        var result = await env.CollectAsync();

        Assert.Equal(1, result.ResumedDeletions);
        Assert.Equal("Deleting", await env.StateAsync(recent));
        Assert.True(await env.ObjectExistsAsync(recent));
        Assert.Equal("none", await env.StateAsync(old));
        Assert.False(await env.ObjectExistsAsync(old));
    }

    [Fact]
    public async Task A_commit_that_references_the_Blob_while_the_mark_holds_its_row_waits_and_leaves_RefCount_right_and_the_mark_cleared()
    {
        await using var env = await CreateAsync();
        var tree = await new TreeDriver(env.Db).CreateSpaceAsync();
        var bytes = Encoding.UTF8.GetBytes("seven!!");
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var phone = Guid.NewGuid();
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, phone, tree.Owner.Value,
            DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        await using (var scope = env.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().StoreBlobAsync(sha, new MemoryStream(bytes), bytes.Length, CancellationToken.None);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = 0;
        env.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Blobs && Interlocked.Exchange(ref paused, 1) == 0)
            {
                held.TrySetResult();
                await release.Task;
            }
        };
        var gc = Task.Run(env.CollectAsync);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var commit = Task.Run(async () =>
        {
            await using var scope = env.Db.Scope();
            var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(sha, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(tree.Root.Id.Value, "doc.txt", sha, bytes.Length, Start, phone), CancellationToken.None);
        });
        await Task.Delay(1500);
        Assert.False(commit.IsCompleted); // the mark holds the row

        release.TrySetResult();
        var marked = await gc.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.IsType<CommitVersionResult.Created>(await commit.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(1, marked.Marked);
        var hash = new BlobHash(sha);
        Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{sha}'"));
        Assert.True(await NotMarkedAsync(env, hash));
        env.Clock.Now = Start.AddDays(8);
        var later = await env.CollectAsync();
        Assert.Equal(0, later.BlobsDeleted);
        Assert.True(await env.ObjectExistsAsync(hash));
    }
}
