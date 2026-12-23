using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0062 on PostgreSQL: <c>PurgeTrash</c> against the real locks (storage.md 6.4, 6.7): batches, resumption after a crash, the order of the
/// locks (N1) and the counters of what was actually deleted (N5).
/// </summary>
public sealed class TrashPurgePersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingEvents : IStorageEventPublisher
    {
        public List<IStorageEvent> Published { get; } = [];

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            lock (Published)
                Published.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig(StorageTestDatabase db, string root, TreeDriver tree, RecordingEvents events) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public TreeDriver Tree { get; } = tree;
        public RecordingEvents Events { get; } = events;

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
    }

    private async Task<Rig> NewRigAsync(int attempts = 3)
    {
        var root = Path.Combine(Path.GetTempPath(), "trash-purge-" + Guid.NewGuid().ToString("N"));
        var events = new RecordingEvents();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IStorageEventPublisher>(events);
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        }, new TransactionRetrySettings(attempts, TimeSpan.FromMilliseconds(10)));
        return new Rig(db, root, await new TreeDriver(db).CreateSpaceAsync(), events);
    }

    private static readonly DateTimeOffset Mtime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Phone = Guid.NewGuid();

    private static CurrentPrincipal PhoneOf(TreeDriver tree) => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, tree.Owner.Value, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static NodeId OrderedId(byte first)
    {
        var bytes = new byte[16];
        Random.Shared.NextBytes(bytes);
        bytes[0] = first;
        return new NodeId(new Guid(bytes, bigEndian: true));
    }

    private static async Task<T> InScopeAsync<T>(Rig rig, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = rig.Db.Scope();
        return await action(scope.ServiceProvider);
    }

    private static Task<CommitVersionResult> CommitAsync(Rig rig, Node parent, string name, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = PhoneOf(rig.Tree);
        return InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent.Id.Value, name, hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
    }

    private static PurgeTrash NewPurge(IServiceProvider sp, int batchSize) => new(
        sp.GetRequiredService<INodeRepository>(), sp.GetRequiredService<ISpaceRepository>(), sp.GetRequiredService<IFileVersionRepository>(),
        sp.GetRequiredService<INodeVersioningOverrideRepository>(), sp.GetRequiredService<IBlobIndex>(), sp.GetRequiredService<IUsageCounterStore>(),
        sp.GetRequiredService<IUserQuotaRepository>(), sp.GetRequiredService<IStorageUnitOfWork>(), sp.GetRequiredService<IStorageSettings>(), sp.GetRequiredService<NodeAccessGuard>(),
        sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<IStorageEventPublisher>(), sp.GetRequiredService<TimeProvider>()) { BatchSize = batchSize };

    private static Task PurgeAsync(Rig rig, Node node, int batchSize = 500) => InScopeAsync(rig, async sp =>
    {
        await NewPurge(sp, batchSize).PurgeNodeAsync(rig.Tree.OwnerPrincipal, node.Id.Value, true, null, CancellationToken.None);
        return 0;
    });

    private static Task RestoreAsync(Rig rig, Node node) => InScopeAsync(rig, async sp =>
    {
        await sp.GetRequiredService<NodeTrash>().RestoreAsync(rig.Tree.OwnerPrincipal, node.Id.Value, null, null, CancellationToken.None);
        return 0;
    });

    private static Task<long> SpaceUsageAsync(Rig rig) =>
        rig.Db.ScalarAsync<long>("SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space'");

    private static Task<long> RefCountsAsync(Rig rig) => rig.Db.ScalarAsync<long>("SELECT coalesce(sum(\"RefCount\"), 0)::bigint FROM storage.blobs");

    private static Task<long> VersionsAsync(Rig rig) => rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.file_versions");

    private static Task<long> NodeCountAsync(Rig rig) => rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.nodes");

    private static async Task<Node> FolderWithFilesAsync(Rig rig, int files)
    {
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        for (var i = 0; i < files; i++)
            Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, $"f{i}.txt", $"content-{i}"));
        return folder;
    }

    // Escenario: purga interrumpida y reanudada (PurgeStartedAt, purge_in_progress, sin descontar dos veces)
    [Fact]
    public async Task A_purge_interrupted_at_the_second_batch_blocks_the_restore_and_resumes_without_discounting_twice()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 12);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        Assert.True(await SpaceUsageAsync(rig) > 0);
        var batches = 0;
        rig.Db.Hook.OnLock = (point, _, _) =>
        {
            if (point == StorageLockPoints.PurgeBatch && Interlocked.Increment(ref batches) == 2)
                throw new InvalidOperationException("crash");
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<Exception>(() => PurgeAsync(rig, folder, batchSize: 2));

        Assert.Equal(1L, await rig.Db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"Id\" = '{folder.Id.Value}' AND \"PurgeStartedAt\" IS NOT NULL"));
        Assert.InRange(await VersionsAsync(rig), 1, 11);
        var restore = await Assert.ThrowsAsync<NodeException>(() => RestoreAsync(rig, folder));
        Assert.Equal("purge_in_progress", restore.Code);

        rig.Db.Hook.OnLock = null;
        // The daily pass resumes it although it has not expired: PurgeStartedAt is what selects it.
        var resumed = await InScopeAsync(rig, sp => NewPurge(sp, 2).ExecuteExpiredAsync(CancellationToken.None));
        Assert.Equal(1, resumed.RootsPurged);
        Assert.Equal(0, resumed.FailedRoots);

        // What the incremental discounts left equals what a recount from the Versions says.
        await InScopeAsync(rig, async sp =>
        {
            var counters = sp.GetRequiredService<IUsageCounterStore>();
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForSpace(rig.Tree.Space.Id), CancellationToken.None));
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForUser(rig.Tree.Owner), CancellationToken.None));
            return 0;
        });
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await SpaceUsageAsync(rig));
        Assert.Equal(1L, await NodeCountAsync(rig)); // only the Space root
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.node_closure WHERE \"DescendantId\" <> \"AncestorId\""));
        Assert.Equal(12, rig.Events.Published.OfType<FileVersionPurged>().Select(e => e.VersionId).Distinct().Count());
    }

    // Escenario: restaurar durante la purga (determinista con los ganchos)
    [Fact]
    public async Task A_restore_that_arrives_while_a_batch_is_held_ends_with_purge_in_progress()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 4);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        var firstBatchHeld = Signal();
        var release = Signal();
        var batches = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.PurgeBatch && Interlocked.Increment(ref batches) == 1)
            {
                firstBatchHeld.TrySetResult();
                await release.Task;
            }
        };
        var purge = PurgeAsync(rig, folder, batchSize: 2);
        await Within(firstBatchHeld.Task);

        var restore = RestoreAsync(rig, folder);
        await Task.Delay(500);
        Assert.False(restore.IsCompleted); // the batch holds the subtree FOR UPDATE
        release.SetResult();
        await Within(purge);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Within(restore));
        Assert.True(error is NodeException { Code: "purge_in_progress" or "node_not_found" or "not_in_trash" }, error.ToString());
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await SpaceUsageAsync(rig));
    }

    // Escenario: un Blob compartido con otro fichero conserva su referencia
    [Fact]
    public async Task Purging_a_folder_keeps_the_reference_of_a_Blob_shared_with_a_live_file()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "same"));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, rig.Tree.Root, "b.txt", "same"));
        await rig.Tree.TrashWithUseCaseAsync(folder);

        await PurgeAsync(rig, folder);

        Assert.Equal(1L, await RefCountsAsync(rig));
        Assert.Equal(1L, await VersionsAsync(rig));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.blobs WHERE \"OrphanedAt\" IS NOT NULL"));
        Assert.Equal(4L, await SpaceUsageAsync(rig));
    }

    // Escenario (N1): purga contra un alta de Version sobre un fichero con Id menor que su carpeta (sin interbloqueo ni 5xx)
    [Fact]
    public async Task A_commit_on_a_file_with_a_lower_id_than_its_trashed_folder_crosses_the_purge_without_a_deadlock()
    {
        await using var rig = await NewRigAsync(attempts: 1); // a deadlock that a retry would hide fails the test
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos", id: OrderedId(0xF0));
        await rig.Tree.AddAsync(fotos, "F.txt", NodeKind.File, OrderedId(0x01));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, fotos, "F.txt", "v1"));
        await rig.Tree.TrashWithUseCaseAsync(fotos);
        var held = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.PurgeBatch)
            {
                held.TrySetResult();
                await release.Task;
            }
        };
        var purge = PurgeAsync(rig, fotos, batchSize: 1);
        await Within(held.Task);
        var commit = CommitAsync(rig, fotos, "F.txt", "v2").ContinueWith(t => t);
        await Task.Delay(500);
        release.SetResult();

        await Within(purge);
        var outcome = await Within(commit);
        // The commit loses against the purge: a clean answer (not in trash / not found), never a deadlock or an unexpected exception.
        Assert.True(outcome.Status == TaskStatus.RanToCompletion || outcome.Exception!.GetBaseException() is NodeException, outcome.Exception?.ToString());
        if (outcome.Status == TaskStatus.RanToCompletion)
            Assert.IsNotType<CommitVersionResult.Created>(await outcome);
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await SpaceUsageAsync(rig));
    }

    private static readonly AsyncLocal<string?> Who = new();

    private static Task PurgeAsAsync(Rig rig, string who, Node node, int batchSize) => Task.Run(async () =>
    {
        Who.Value = who;
        await PurgeAsync(rig, node, batchSize);
    });

    // Escenario (N5, lotes obsoletos): la segunda purga espera el bloqueo de un lote posterior, el lote que leyo ya lo borro la primera y ella no sale
    // hasta que la raiz desaparece (no responde 204 con la raiz viva). Sin FOR UPDATE en los lotes posteriores la segunda no esperaria.
    [Fact]
    public async Task A_second_purge_that_loses_a_later_batch_keeps_going_until_the_root_is_gone()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 9);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        var held = Signal();
        var release = Signal();
        var batchesOfA = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point != StorageLockPoints.PurgeBatch || Who.Value != "A")
                return;
            var n = Interlocked.Increment(ref batchesOfA);
            if (n == 2)
            {
                held.TrySetResult();
                await release.Task;
            }
            else if (n > 2)
                await Task.Delay(1000); // A stays slow: B cannot be done before the root is gone
        };
        var a = PurgeAsAsync(rig, "A", folder, 2);
        await Within(held.Task);

        var b = PurgeAsAsync(rig, "B", folder, 2);
        await Task.Delay(500);
        Assert.False(b.IsCompleted, "B must wait for the row locks of the batch that A holds"); // fails without FOR UPDATE in later batches
        release.SetResult();

        await Within(b.ContinueWith(_ => 0), 60);
        Assert.Equal(0L, await NodeCountOfAsync(rig, folder)); // fails if B answers success with the root alive
        await Within(a, 60);
        Assert.True(b.Status == TaskStatus.RanToCompletion || b.Exception!.GetBaseException() is NodeException { Code: "node_not_found" or "not_in_trash" }, b.Exception?.ToString());
        Assert.Equal(0L, await SpaceUsageAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await VersionsAsync(rig));
        var versions = rig.Events.Published.OfType<FileVersionPurged>().Select(e => e.VersionId).ToList();
        Assert.Equal(9, versions.Count);
        Assert.Equal(9, versions.Distinct().Count());
        var nodes = rig.Events.Published.OfType<NodePurged>().SelectMany(e => e.NodeIds).ToList();
        Assert.Equal(10, nodes.Count);
        Assert.Equal(10, nodes.Distinct().Count());
    }

    private static Task<long> NodeCountOfAsync(Rig rig, Node node) => rig.Db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"Id\" = '{node.Id.Value}'");

    // Escenario: restaurar y purgar a la vez, gana la restauracion: la purga responde not_in_trash sin borrar nada
    [Fact]
    public async Task A_purge_that_waits_for_a_restore_answers_not_in_trash_and_deletes_nothing()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 3);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        var holdsTree = Signal();
        var release = Signal();
        var held = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Subtree && Interlocked.Increment(ref held) == 1)
            {
                holdsTree.TrySetResult();
                await release.Task;
            }
        };
        var restore = RestoreAsync(rig, folder);
        await Within(holdsTree.Task);

        var purge = PurgeAsync(rig, folder, batchSize: 2);
        await Task.Delay(500);
        Assert.False(purge.IsCompleted); // waits for the Space lock that the restore holds
        release.SetResult();

        await Within(restore);
        var error = await Assert.ThrowsAsync<NodeException>(() => Within(purge));
        Assert.Equal("not_in_trash", error.Code);
        Assert.Equal(3L, await VersionsAsync(rig));
        Assert.Equal(1L, await NodeCountOfAsync(rig, folder));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"PurgeStartedAt\" IS NOT NULL"));
        Assert.Empty(rig.Events.Published.OfType<FileVersionPurged>());
    }

    // Escenario: purga contra alta de Version sobre el mismo Blob (gancho de 0044 tras el bloqueo de los Blobs de la purga)
    [Fact]
    public async Task A_commit_of_the_same_content_waits_for_the_purge_that_holds_the_Blob_and_keeps_its_reference()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "same"));
        await rig.Tree.TrashWithUseCaseAsync(folder);
        var holdsBlob = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Blobs && Who.Value == "P")
            {
                holdsBlob.TrySetResult();
                await release.Task;
            }
        };
        var purge = PurgeAsAsync(rig, "P", folder, 500);
        await Within(holdsBlob.Task);

        var commit = CommitAsync(rig, rig.Tree.Root, "b.txt", "same");
        await Task.Delay(500);
        Assert.False(commit.IsCompleted); // the Blob row is locked by the purge
        release.SetResult();

        await Within(purge);
        Assert.IsType<CommitVersionResult.Created>(await Within(commit));
        Assert.Equal(1L, await RefCountsAsync(rig));
        Assert.Equal(1L, await VersionsAsync(rig));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("SELECT count(*) FROM storage.blobs WHERE \"OrphanedAt\" IS NOT NULL"));
        Assert.Equal(4L, await SpaceUsageAsync(rig));
        await InScopeAsync(rig, async sp =>
        {
            Assert.Equal(0L, await sp.GetRequiredService<IUsageCounterStore>().RecomputeAsync(UsageScope.ForSpace(rig.Tree.Space.Id), CancellationToken.None));
            return 0;
        });
    }

    // Migracion AddNodesParentIndex: sin este indice, la comprobacion de la FK ParentId hace un recorrido completo por cada Nodo borrado
    [Fact]
    public async Task The_nodes_table_has_a_plain_index_on_ParentId()
    {
        await using var rig = await NewRigAsync();

        var definition = await rig.Db.ScalarAsync<string>("SELECT indexdef FROM pg_indexes WHERE schemaname = 'storage' AND tablename = 'nodes' AND indexname = 'ix_nodes_parent'");

        Assert.Contains("(\"ParentId\")", definition);
        Assert.DoesNotContain("WHERE", definition);
    }

    // Escenario (N5): dos purgas concurrentes de la misma raiz descuentan una sola vez
    [Fact]
    public async Task Two_purges_of_the_same_root_discount_the_counters_once()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 3);
        await rig.Tree.TrashWithUseCaseAsync(folder);

        var results = await Within(Task.WhenAll(
            PurgeAsync(rig, folder, batchSize: 2).ContinueWith(t => t.Exception?.GetBaseException()),
            PurgeAsync(rig, folder, batchSize: 2).ContinueWith(t => t.Exception?.GetBaseException())));

        Assert.All(results, e => Assert.True(e is null or NodeException { Code: "node_not_found" or "not_in_trash" }, e?.ToString()));
        Assert.Equal(0L, await SpaceUsageAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(3, rig.Events.Published.OfType<FileVersionPurged>().Count());
    }

    // Escenario: la purga de caducados toma las raices vencidas y deja las demas
    [Fact]
    public async Task The_expired_pass_purges_the_expired_roots_and_keeps_the_others()
    {
        await using var rig = await NewRigAsync();
        var old = await rig.Tree.AddAsync(rig.Tree.Root, "Old");
        var fresh = await rig.Tree.AddAsync(rig.Tree.Root, "Fresh");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, old, "a.txt", "old-content"));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, fresh, "b.txt", "fresh-content"));
        await rig.Tree.TrashWithUseCaseAsync(old);
        await rig.Tree.TrashWithUseCaseAsync(fresh);
        await rig.Db.ScalarAsync<long>($"WITH u AS (UPDATE storage.nodes SET \"TrashedAt\" = now() - interval '400 days' WHERE \"Id\" = '{old.Id.Value}' RETURNING 1) SELECT count(*) FROM u");

        var result = await InScopeAsync(rig, sp => NewPurge(sp, 500).ExecuteExpiredAsync(CancellationToken.None));

        Assert.Equal(1, result.RootsPurged);
        Assert.Equal(0, result.FailedRoots);
        Assert.Equal(1L, await VersionsAsync(rig));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"Id\" = '{old.Id.Value}'"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"Id\" = '{fresh.Id.Value}'"));
    }
}
