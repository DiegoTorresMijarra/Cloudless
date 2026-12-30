using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Devices;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0061 on PostgreSQL: <c>NodeTrash</c> and its protocol (storage.md 6.4, 6.7) against the real locks, with the pause hook of 0044 to
/// force the interleavings, and the guarantee of the closed window of READ COMMITTED (note left by 0053).
/// </summary>
public sealed class NodeTrashPersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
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

    private sealed class NullEvents : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Rig(StorageTestDatabase db, string root, TreeDriver tree) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public TreeDriver Tree { get; } = tree;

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

    /// <param name="attempts">Attempts of a transaction. 1 makes a deadlock (40P01) or a serialization failure surface instead of being retried.</param>
    /// <param name="customize">Extra registrations.</param>
    private async Task<Rig> NewRigAsync(int attempts = 3, Action<IServiceCollection>? customize = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "node-trash-" + Guid.NewGuid().ToString("N"));
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IStorageEventPublisher>(new NullEvents());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
            customize?.Invoke(services);
        }, new TransactionRetrySettings(attempts, TimeSpan.FromMilliseconds(10)));
        return new Rig(db, root, await new TreeDriver(db).CreateSpaceAsync());
    }

    private static readonly DateTimeOffset Mtime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static CurrentPrincipal Lucia(TreeDriver tree) => tree.OwnerPrincipal;

    private static readonly Guid Phone = Guid.NewGuid();

    /// <summary>The Device of "lucia" that uploads: Versions are committed by a Device principal.</summary>
    private static CurrentPrincipal PhoneOf(TreeDriver tree) => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, tree.Owner.Value,
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static bool Is(string key, Node node) => key.Equals(node.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase);

    private static NodeId OrderedId(byte first)
    {
        var bytes = new byte[16];
        Random.Shared.NextBytes(bytes);
        bytes[0] = first;
        return new NodeId(new Guid(bytes, bigEndian: true));
    }

    private static Task<int> CountAsync(Rig rig, string sql) => rig.Db.ScalarAsync<int>($"SELECT count(*)::int FROM {sql}");

    private static Task<int> ActiveUnderInactiveAsync(Rig rig) =>
        CountAsync(rig, "storage.nodes n JOIN storage.nodes p ON p.\"Id\" = n.\"ParentId\" WHERE n.\"State\" = 'Active' AND p.\"State\" <> 'Active'");

    private static Task<long> ClosureMismatchesAsync(Rig rig) => rig.Db.ScalarAsync<long>("""
        WITH RECURSIVE chain(d, a, depth) AS (
            SELECT "Id", "Id", 0 FROM storage.nodes
            UNION ALL
            SELECT c.d, n."ParentId", c.depth + 1 FROM chain c JOIN storage.nodes n ON n."Id" = c.a WHERE n."ParentId" IS NOT NULL),
        expected AS (SELECT d, a, depth FROM chain),
        actual AS (SELECT "DescendantId" AS d, "AncestorId" AS a, "Depth" AS depth FROM storage.node_closure)
        SELECT (SELECT count(*) FROM (SELECT * FROM expected EXCEPT SELECT * FROM actual) x)
             + (SELECT count(*) FROM (SELECT * FROM actual EXCEPT SELECT * FROM expected) y)
        """);

    private static Task<long> SpaceUsageAsync(Rig rig) =>
        rig.Db.ScalarAsync<long>("SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space'");

    private static async Task<T> InScopeAsync<T>(Rig rig, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = rig.Db.Scope();
        return await action(scope.ServiceProvider);
    }

    private static Task<TrashedNode> TrashAsync(Rig rig, Node node) => rig.Tree.TrashWithUseCaseAsync(node);

    private static Task RestoreAsync(Rig rig, Node node, string? newName = null) =>
        InScopeAsync(rig, async sp =>
        {
            await sp.GetRequiredService<NodeTrash>().RestoreAsync(Lucia(rig.Tree), node.Id.Value, newName, null, CancellationToken.None);
            return 0;
        });

    private static Task<NodeView> CreateFolderAsync(Rig rig, Node parent, string name) =>
        InScopeAsync(rig, sp => sp.GetRequiredService<NodeUseCases>().CreateFolderAsync(Lucia(rig.Tree), parent.Id.Value, name, null, CancellationToken.None));

    /// <summary>
    /// Inserts a child the way a use case does (FOR SHARE on the parent, Node, closure) but keeps the transaction open until
    /// <paramref name="release"/> completes, so a test can place a writer between the statements of another transaction.
    /// </summary>
    private static async Task<Node> InsertHeldAsync(Rig rig, Node parent, string name, TaskCompletionSource<Node> inserted, Task release)
    {
        await using var scope = rig.Db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var lockedParent = await nodes.LockParentForInsertAsync(parent.Id, ct) ?? throw new InvalidOperationException("no parent");
            var ancestors = (await nodes.GetAncestorsAsync(lockedParent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var child = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create(name), lockedParent, ancestors, TreeDriver.MaxDepth, null, TreeDriver.Now);
            await nodes.AddAsync(child, ct);
            inserted.TrySetResult(child);
            await release;
            return child;
        }, CancellationToken.None);
    }

    private static async Task<Node> AddDeviceRootAsync(Rig rig, string name, Guid deviceId)
    {
        await using var scope = rig.Db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var parent = (await nodes.LockParentForInsertAsync(rig.Tree.Root.Id, ct))!;
            var node = Node.CreateChild(NodeId.New(), NodeKind.DeviceRoot, NodeName.Create(name), parent, [], TreeDriver.MaxDepth, new DeviceId(deviceId), TreeDriver.Now);
            await nodes.AddAsync(node, ct);
            return node;
        }, CancellationToken.None);
    }

    private sealed class OneDevice(IdentityDeviceSummary device) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Task.FromResult<IdentityUserSummary?>(null);
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => Task.FromResult<Guid?>(device.UserId);
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => Task.FromResult<IdentityDeviceSummary?>(deviceId == device.Id ? device : null);
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private static async Task<string> FailureOf(Func<Task> action) => (await Assert.ThrowsAsync<NodeException>(action)).Code;

    private static async Task CommitAsync(Rig rig, Node parent, string name, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = PhoneOf(rig.Tree);
        var result = await InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent.Id.Value, name, hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
        Assert.IsType<CommitVersionResult.Created>(result);
    }

    // Escenario: enviar una carpeta a la papelera (nodeCount 5, el uso no cambia, las Versiones se conservan)
    [Fact]
    public async Task Trashing_a_folder_keeps_the_usage_the_versions_and_the_blobs()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        foreach (var name in new[] { "a.jpg", "b.jpg", "c.jpg" })
            await CommitAsync(rig, year, name, "content of " + name);
        var usage = await SpaceUsageAsync(rig);
        Assert.True(usage > 0);

        var result = await TrashAsync(rig, fotos);

        Assert.Equal(5, result.NodeCount);
        Assert.Equal(usage, await SpaceUsageAsync(rig));
        Assert.Equal(3, await CountAsync(rig, "storage.file_versions"));
        Assert.Equal(3, await CountAsync(rig, "storage.blobs WHERE \"RefCount\" = 1"));
        Assert.Equal(0, await CountAsync(rig, "storage.nodes WHERE \"State\" = 'Active' AND \"Id\" <> '" + rig.Tree.Root.Id.Value + "'"));
        Assert.Equal(5, await CountAsync(rig, $"storage.nodes WHERE \"State\" = 'Trashed' AND \"TrashRootId\" = '{fotos.Id.Value}'"));

        var listing = await InScopeAsync(rig, sp => sp.GetRequiredService<NodeTrash>().ListAsync(Lucia(rig.Tree), rig.Tree.Space.Id.Value, null, null, CancellationToken.None));
        var entry = Assert.Single(listing.Items);
        Assert.Equal(("Fotos", "/Fotos", usage), (entry.Name, entry.OriginalPath, entry.SizeBytes));
        Assert.Equal(TimeSpan.FromDays(30), entry.ExpiresAt - entry.TrashedAt);

        await RestoreAsync(rig, fotos);
        Assert.Equal(usage, await SpaceUsageAsync(rig));
        Assert.Equal(5, await CountAsync(rig, "storage.nodes WHERE \"State\" = 'Active' AND \"Id\" <> '" + rig.Tree.Root.Id.Value + "'"));
        Assert.Equal(0, await ClosureMismatchesAsync(rig));
    }

    // Escenario: el nombre queda libre / restaurar con el nombre ocupado
    [Fact]
    public async Task The_name_is_free_while_in_the_trash_and_restoring_over_it_needs_a_new_name()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        await TrashAsync(rig, fotos);

        var again = await CreateFolderAsync(rig, rig.Tree.Root, "Fotos");

        Assert.NotEqual(fotos.Id.Value, again.Id);
        Assert.Equal("name_conflict", await FailureOf(() => RestoreAsync(rig, fotos)));
        Assert.Equal(NodeState.Trashed, (await rig.Tree.GetAsync(fotos)).State);
        await RestoreAsync(rig, fotos, "Fotos (restaurada)");
        var restored = await rig.Tree.GetAsync(fotos);
        Assert.Equal(("Fotos (restaurada)", NodeState.Active), (restored.Name.Value, restored.State));
        Assert.Equal(0, await ClosureMismatchesAsync(rig));
    }

    // Escenarios: padre en la papelera, restaurar un elemento que no es raíz de papelera
    [Fact]
    public async Task Nested_trash_roots_restore_from_the_top_and_a_descendant_is_not_a_trash_root()
    {
        await using var rig = await NewRigAsync();
        var a = await rig.Tree.AddAsync(rig.Tree.Root, "A");
        var b = await rig.Tree.AddAsync(a, "B");
        var file = await rig.Tree.AddAsync(b, "f.txt", NodeKind.File);
        await TrashAsync(rig, b);
        await TrashAsync(rig, a);

        Assert.Equal("parent_in_trash", await FailureOf(() => RestoreAsync(rig, b)));
        Assert.Equal("not_a_trash_root", await FailureOf(() => RestoreAsync(rig, file)));
        await RestoreAsync(rig, a);
        Assert.Equal(NodeState.Trashed, (await rig.Tree.GetAsync(b)).State); // it was trashed on its own: it stays there
        await RestoreAsync(rig, b);

        Assert.Equal(0, await CountAsync(rig, "storage.nodes WHERE \"State\" = 'Trashed'"));
        Assert.Equal(0, await ClosureMismatchesAsync(rig));
    }

    // Escenario: restaurar un DeviceRoot duplicado
    [Fact]
    public async Task Restoring_a_device_root_while_the_device_has_another_active_one_is_device_root_conflict_and_changes_nothing()
    {
        await using var rig = await NewRigAsync();
        var first = await rig.Tree.AddAsync(rig.Tree.Root, "Portátil", NodeKind.DeviceRoot);
        await TrashAsync(rig, first);
        await InScopeAsync(rig, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var parent = (await nodes.LockParentForInsertAsync(rig.Tree.Root.Id, ct))!;
                await nodes.AddAsync(Node.CreateChild(NodeId.New(), NodeKind.DeviceRoot, NodeName.Create("Portátil (otro)"), parent, [], 128, first.DeviceId, TreeDriver.Now), ct);
                return 0;
            }, CancellationToken.None);
            return 0;
        });

        Assert.Equal("device_root_conflict", await FailureOf(() => RestoreAsync(rig, first)));

        var stored = await rig.Tree.GetAsync(first);
        Assert.Equal((NodeState.Trashed, "Portátil"), (stored.State, stored.Name.Value));
        Assert.Equal(1, await CountAsync(rig, "storage.nodes WHERE \"Kind\" = 'DeviceRoot' AND \"State\" = 'Active'"));
    }

    // Nota de 0053: ventana de READ COMMITTED. Gancho Subtree y una inserción que cierra su transacción mientras la papelera espera una fila.
    [Fact]
    public async Task A_node_inserted_while_the_trash_waits_for_the_subtree_locks_ends_in_the_trash_with_it()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        var inserterHoldsYear = Signal();
        var releaseInserter = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.ParentForInsert && Is(key, year))
            {
                inserterHoldsYear.TrySetResult();
                await releaseInserter.Task;
            }
        };

        var inserter = rig.Tree.AddAsync(year, "nuevo"); // holds 2026 FOR SHARE, inserts after the pause
        await Within(inserterHoldsYear.Task);
        var trash = TrashAsync(rig, fotos); // computes the subtree without "nuevo" and waits for the row of 2026
        await Task.Delay(500);
        Assert.False(trash.IsCompleted, "the trash must wait for the share lock on 2026");
        releaseInserter.SetResult();

        await Within(Task.WhenAll(inserter, trash));
        Assert.Equal(3, (await trash).NodeCount); // Fotos, 2026 and the Node that was inserted in the window
    }

    // Nota de 0053, punto fijo: el bloqueo del subárbol se repite hasta no bloquear nada nuevo. Equivalente al test de NodeMovesPersistenceTests.
    // C nace bajo 2026 mientras la papelera espera la fila de 2026; la primera pasada no lo ve y la segunda lo bloquea. Cuando el gancho Subtree
    // se dispara (bloqueo completo), E nace bajo C: con el punto fijo espera el bloqueo de C y acaba en node_in_trash.
    [Fact]
    public async Task A_folder_created_below_a_node_that_only_the_second_locking_pass_sees_cannot_stay_active_under_the_trash()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        var cInserted = new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eInserted = new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseC = Signal();
        var trashDone = Signal();
        Task<Node>? creatingE = null;
        var fired = false;

        // Segment 1 of an ingestion path: C under 2026, still uncommitted, so the FOR NO KEY UPDATE of the trash on 2026 has to wait for it.
        var creatingC = InsertHeldAsync(rig, year, "C", cInserted, releaseC.Task);
        var c = await Within(cInserted.Task);
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.Subtree || fired || !Is(key, fotos))
                return;
            fired = true;
            // The trash holds what it locked. Segment 2 (E under C) starts now: held back by the lock on C if C is part of the locked set,
            // inserted (uncommitted, invisible to the marking statement) if it is not.
            creatingE = InsertHeldAsync(rig, c, "E", eInserted, trashDone.Task);
            await Task.Delay(1000);
        };

        var trash = TrashAsync(rig, fotos);
        await Task.Delay(500);
        Assert.False(trash.IsCompleted, "the trash must wait for the folder being created under 2026");
        releaseC.SetResult();
        await Within(creatingC);
        var trashed = await Within(trash);
        trashDone.SetResult();
        var failure = await Assert.ThrowsAsync<StorageDomainException>(() => Within(creatingE!));

        Assert.Equal(StorageErrorCodes.NodeInTrash, failure.Code);
        Assert.Equal(3, trashed.NodeCount); // Fotos, 2026 and C
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
        Assert.Equal(0, await CountAsync(rig, $"storage.nodes WHERE \"State\" = 'Active' AND \"Id\" <> '{rig.Tree.Root.Id.Value}'"));
        Assert.Equal(0, await ClosureMismatchesAsync(rig));
    }

    // Escenario: subida concurrente al enviar a la papelera
    [Fact]
    public async Task A_commit_interleaved_with_the_trash_ends_in_the_trash_or_in_node_in_trash_and_no_active_node_stays_under_it()
    {
        await using var rig = await NewRigAsync(attempts: 1); // a deadlock that a retry would hide fails the test
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        await CommitAsync(rig, year, "antes.jpg", "before");
        var holdsParent = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.OrderedNode && Is(key, year))
            {
                holdsParent.TrySetResult();
                await release.Task;
            }
        };
        var bytes = System.Text.Encoding.UTF8.GetBytes("after");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = PhoneOf(rig.Tree);

        var commit = InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(year.Id.Value, "despues.jpg", hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
        await Within(holdsParent.Task);
        var trash = TrashAsync(rig, fotos);
        await Task.Delay(500);
        release.SetResult();

        await Within(Task.WhenAll(commit, trash));
        var result = await commit;
        Assert.True(result is CommitVersionResult.Created or CommitVersionResult.NodeInTrash, result.ToString());
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
        Assert.Equal(0, await CountAsync(rig, $"storage.nodes WHERE \"State\" = 'Active' AND \"Id\" <> '{rig.Tree.Root.Id.Value}'"));
        if (result is CommitVersionResult.Created)
            Assert.Equal(1, await CountAsync(rig, $"storage.nodes WHERE \"Name\" = 'despues.jpg' AND \"State\" = 'Trashed' AND \"TrashRootId\" = '{fotos.Id.Value}'"));
    }

    // Escenario: crear una carpeta mientras se envía el padre a la papelera (orden 1: la creación llega primero)
    [Fact]
    public async Task A_folder_created_first_goes_to_the_trash_with_its_parent()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var holdsParent = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.ParentForInsert && Is(key, fotos))
            {
                holdsParent.TrySetResult();
                await release.Task;
            }
        };

        var create = CreateFolderAsync(rig, fotos, "Nueva");
        await Within(holdsParent.Task);
        var trash = TrashAsync(rig, fotos);
        await Task.Delay(500);
        release.SetResult();

        await Within(Task.WhenAll(create, trash));
        Assert.Equal(2, (await trash).NodeCount);
        Assert.Equal(NodeState.Trashed, (await rig.Tree.GetAsync(fotos)).State);
        Assert.Equal(1, await CountAsync(rig, $"storage.nodes WHERE \"Name\" = 'Nueva' AND \"State\" = 'Trashed' AND \"TrashRootId\" = '{fotos.Id.Value}'"));
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
    }

    // (orden 2: la papelera llega primero)
    [Fact]
    public async Task A_folder_created_after_the_trash_took_its_locks_is_node_in_trash()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var trashHolds = Signal();
        var releaseTrash = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && Is(key, fotos))
            {
                trashHolds.TrySetResult();
                await releaseTrash.Task;
            }
        };

        var trash = TrashAsync(rig, fotos);
        await Within(trashHolds.Task);
        var create = CreateFolderAsync(rig, fotos, "Nueva");
        await Task.Delay(500);
        Assert.False(create.IsCompleted, "the creation waits for the subtree lock");
        releaseTrash.SetResult();

        await Within(trash);
        var error = await Assert.ThrowsAsync<NodeException>(() => Within(create));
        Assert.Equal("node_in_trash", error.Code);
        Assert.Equal(0, await CountAsync(rig, "storage.nodes WHERE \"Name\" = 'Nueva'"));
    }

    // Escenario: papelera contra alta de Versión sin interbloqueo (F con Id menor que Fotos)
    [Fact]
    public async Task A_version_of_a_file_with_a_lower_id_than_its_folder_crosses_the_trash_without_a_deadlock()
    {
        await using var rig = await NewRigAsync(attempts: 1); // a deadlock that a retry would hide fails the test
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos", id: OrderedId(0xF0));
        var file = await rig.Tree.AddAsync(fotos, "F.txt", NodeKind.File, OrderedId(0x01));
        await CommitAsync(rig, fotos, "F.txt", "v1");
        var holdsFile = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.OrderedNode && Is(key, file))
            {
                holdsFile.TrySetResult();
                await release.Task;
            }
        };
        var bytes = System.Text.Encoding.UTF8.GetBytes("v2");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = PhoneOf(rig.Tree);

        var commit = InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(fotos.Id.Value, "F.txt", hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
        await Within(holdsFile.Task);
        var trash = TrashAsync(rig, fotos);
        await Task.Delay(500);
        release.SetResult();

        await Within(Task.WhenAll(commit, trash));
        var result = await commit;
        Assert.True(result is CommitVersionResult.Created or CommitVersionResult.NodeInTrash, result.ToString());
        Assert.Equal(2, (await trash).NodeCount);
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
    }

    // Fachada IStorageIngestion.TrashAsync
    [Fact]
    public async Task The_facade_trashes_and_reports_trashed_in_trash_root_and_not_found()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        await rig.Tree.AddAsync(fotos, "2026");

        Task<TrashResult> Facade(Guid id) =>
            InScopeAsync(rig, sp => sp.GetRequiredService<IStorageIngestion>().TrashAsync(Lucia(rig.Tree), id, CancellationToken.None));

        var first = await Facade(fotos.Id.Value);
        var again = await Facade(fotos.Id.Value);
        var root = await Facade(rig.Tree.Root.Id.Value);
        var unknown = await Facade(Guid.NewGuid());

        Assert.Equal(new TrashResult.Trashed(fotos.Id.Value, 2), first);
        Assert.IsType<TrashResult.AlreadyInTrash>(again);
        Assert.IsType<TrashResult.RootNodeImmutable>(root);
        Assert.IsType<TrashResult.NotFound>(unknown);
    }

    // Revisión: la restauración de un DeviceRoot cruzada con EnsureDeviceRoot del mismo Dispositivo. EnsureAsync no crea mientras haya uno en la
    // papelera (device_root_in_trash), así que el cruce nunca llega al índice único: o ve el DeviceRoot en la papelera o ya lo ve restaurado.
    // El 409 device_root_conflict de una restauración lo cubren el test de arriba y el de endpoints (un segundo DeviceRoot activo del Dispositivo).
    [Fact]
    public async Task Restoring_a_device_root_while_EnsureDeviceRoot_runs_for_the_same_device_never_fails_with_a_server_error_and_leaves_one_active_root()
    {
        var deviceId = Guid.NewGuid();
        var device = new IdentityDeviceSummary(deviceId, Guid.NewGuid(), "Portátil", IdentityDevicePlatform.Linux, IdentityDeviceStatus.Active);
        await using var rig = await NewRigAsync(attempts: 1, services => services.AddSingleton<IIdentityQueries>(new OneDevice(device)));
        var first = await AddDeviceRootAsync(rig, "Portátil", deviceId);
        await TrashAsync(rig, first);
        var restoreHoldsParent = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.ParentForInsert && Is(key, rig.Tree.Root))
            {
                restoreHoldsParent.TrySetResult();
                await release.Task;
            }
        };

        var restore = RestoreAsync(rig, first); // holds the parent FOR SHARE, has not marked yet
        await Within(restoreHoldsParent.Task);
        var ensureDuring = await Assert.ThrowsAsync<NodeException>(() => InScopeAsync(rig, sp =>
            sp.GetRequiredService<DeviceRoots>().EnsureAsync(device.Id, rig.Tree.Root.Id.Value, null, CancellationToken.None)));
        release.SetResult();
        await Within(restore);
        var ensureAfter = await InScopeAsync(rig, sp => sp.GetRequiredService<DeviceRoots>().EnsureAsync(device.Id, rig.Tree.Root.Id.Value, null, CancellationToken.None));

        Assert.Equal("device_root_in_trash", ensureDuring.Code);
        Assert.Equal((first.Id.Value, false), (ensureAfter.NodeId, ensureAfter.Created));
        Assert.Equal(1, await CountAsync(rig, "storage.nodes WHERE \"Kind\" = 'DeviceRoot' AND \"State\" = 'Active'"));
        Assert.Equal(0, await CountAsync(rig, "storage.nodes WHERE \"Kind\" = 'DeviceRoot' AND \"State\" = 'Trashed'"));
    }
}
