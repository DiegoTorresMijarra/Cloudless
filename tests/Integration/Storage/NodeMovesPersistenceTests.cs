using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using PrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0053: rename and move on PostgreSQL (storage.md 6.4). Authorization is a fake that allows everything and audit and events are
/// captured: what is under test is the tree, the closure, the Versions that must stay untouched and the locks.
/// </summary>
public sealed class NodeMovesPersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(DeviceCloud.Identity.Contracts.CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(false));
    }

    private sealed class Capture : IAuditLog, IStorageEventPublisher
    {
        public List<AuditRecord> Audit { get; } = [];
        public List<IStorageEvent> Events { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (Audit)
                Audit.Add(record);
            return Task.CompletedTask;
        }

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            lock (Events)
                Events.Add(@event);
            return Task.CompletedTask;
        }
    }

    private static readonly CurrentPrincipal Lucia = new(DeviceCloud.Identity.Contracts.PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(),
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private readonly Capture _capture = new();

    private Task<StorageTestDatabase> NewDatabaseAsync() =>
        fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(_capture);
            services.AddSingleton<IStorageEventPublisher>(_capture);
        }, new TransactionRetrySettings(1, TimeSpan.FromMilliseconds(10)));

    private static async Task UpdateAsync(StorageTestDatabase db, Node node, string? name = null, Node? parent = null, bool confirm = false)
    {
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<NodeMoves>()
            .UpdateAsync(Lucia, node.Id.Value, new UpdateNodeCommand(name, parent?.Id.Value, confirm), null, CancellationToken.None);
    }

    private static async Task<NodeException> FailureAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (NodeException e)
        {
            return e;
        }
        throw new Xunit.Sdk.XunitException("The operation was expected to fail.");
    }

    private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30));

    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromSeconds(30));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Rows of <c>NodeClosure</c> that differ from the ones the <c>ParentId</c> chains imply, in both directions. Zero when the closure is right.</summary>
    private static Task<long> ClosureMismatchesAsync(StorageTestDatabase db) => db.ScalarAsync<long>("""
        WITH RECURSIVE chain(d, a, depth) AS (
            SELECT "Id", "Id", 0 FROM storage.nodes
            UNION ALL
            SELECT c.d, n."ParentId", c.depth + 1 FROM chain c JOIN storage.nodes n ON n."Id" = c.a WHERE n."ParentId" IS NOT NULL),
        expected AS (SELECT d, a, depth FROM chain),
        actual AS (SELECT "DescendantId" AS d, "AncestorId" AS a, "Depth" AS depth FROM storage.node_closure)
        SELECT (SELECT count(*) FROM (SELECT * FROM expected EXCEPT SELECT * FROM actual) x)
             + (SELECT count(*) FROM (SELECT * FROM actual EXCEPT SELECT * FROM expected) y)
        """);

    private static async Task<long> VersionsAndBlobsFingerprintAsync(StorageTestDatabase db) => await db.ScalarAsync<long>("""
        SELECT (SELECT count(*) FROM storage.file_versions) * 1000000
             + (SELECT count(*) FROM storage.blobs) * 1000
             + COALESCE((SELECT sum("RefCount") FROM storage.blobs), 0)::bigint
        """);

    private static async Task AddVersionsAsync(StorageTestDatabase db, TreeDriver tree, Node file, int nonCurrent, int seed)
    {
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            for (var i = 0; i <= nonCurrent; i++)
            {
                var hash = new BlobHash((seed * 100 + i).ToString("x").PadLeft(64, '0'));
                await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, TreeDriver.Now, ct);
                await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, TreeDriver.Now, ct);
                var by = new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner);
                var mtime = TreeDriver.Now.AddDays(-(nonCurrent - i));
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, hash, 10, mtime, TreeDriver.Now, by, null, i == nonCurrent, i < nonCurrent ? TreeDriver.Now : null), ct);
            }
            return 0;
        }, CancellationToken.None);
    }

    // Escenario: renombrar
    [Fact]
    public async Task Renaming_a_folder_keeps_its_children_Versions_and_Blobs()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var file = await tree.AddAsync(fotos, "a.jpg", NodeKind.File);
        await AddVersionsAsync(db, tree, file, 2, 1);
        var before = await VersionsAndBlobsFingerprintAsync(db);

        await UpdateAsync(db, fotos, name: "Fotografías");

        Assert.Equal("Fotografías", (await tree.GetAsync(fotos)).Name.Value);
        Assert.Equal(before, await VersionsAndBlobsFingerprintAsync(db));
        Assert.Equal(0, await ClosureMismatchesAsync(db));
        Assert.Equal(new[] { StorageAuditActions.NodeRenamed }, _capture.Audit.Select(a => a.Action));
    }

    // Escenario: mover un subárbol
    [Fact]
    public async Task Moving_a_subtree_rewrites_the_closure_and_leaves_Versions_and_Blobs_alone()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var y2026 = await tree.AddAsync(fotos, "2026");
        var sub = await tree.AddAsync(y2026, "Verano");
        var files = new List<Node>();
        foreach (var (name, parent, seed) in new[] { ("a.jpg", y2026, 1), ("b.jpg", y2026, 2), ("c.jpg", sub, 3) })
        {
            var file = await tree.AddAsync(parent, name, NodeKind.File);
            await AddVersionsAsync(db, tree, file, 1, seed);
            files.Add(file);
        }
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        var before = await VersionsAndBlobsFingerprintAsync(db);

        await UpdateAsync(db, y2026, parent: archivo);

        var path = (await tree.AncestorsAsync(files[2])).OrderByDescending(a => a.Depth).Select(a => a.Node).ToList();
        Assert.Equal([tree.Root.Id.Value, archivo.Id.Value, y2026.Id.Value, sub.Id.Value, files[2].Id.Value], path);
        Assert.Equal(before, await VersionsAndBlobsFingerprintAsync(db));
        Assert.Equal(0, await ClosureMismatchesAsync(db));
        var audit = Assert.Single(_capture.Audit);
        Assert.Equal((StorageAuditActions.NodeMoved, y2026.Id.Value), (audit.Action, audit.NodeId));
        Assert.Equal((fotos.Id.Value.ToString(), archivo.Id.Value.ToString()), (audit.Details["oldParentId"], audit.Details["newParentId"]));
        var space = tree.Root.SpaceId.Value;
        Assert.Equal(new NodeMoved(y2026.Id.Value, fotos.Id.Value, archivo.Id.Value) { OldSpaceId = space, NewSpaceId = space }, Assert.Single(_capture.Events));
    }

    // Escenario: colisión de nombre en el destino
    [Fact]
    public async Task A_name_collision_in_the_destination_or_when_renaming_changes_nothing()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var y2026 = await tree.AddAsync(fotos, "2026");
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        await tree.AddAsync(archivo, "2026");

        var move = await FailureAsync(UpdateAsync(db, y2026, parent: archivo));
        var rename = await FailureAsync(UpdateAsync(db, fotos, name: "ARCHIVO"));

        Assert.Equal(("name_conflict", "name_conflict"), (move.Code, rename.Code));
        Assert.Equal(fotos.Id, (await tree.GetAsync(y2026)).ParentId);
        Assert.Equal("Fotos", (await tree.GetAsync(fotos)).Name.Value);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
        Assert.Empty(_capture.Audit);
        Assert.Empty(_capture.Events);
    }

    // Escenario: mover dentro de sí mismo
    [Fact]
    public async Task Moving_a_folder_below_its_own_descendant_is_invalid_move()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");

        Assert.Equal("invalid_move", (await FailureAsync(UpdateAsync(db, a, parent: b))).Code);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    // Escenario: Nodo raíz
    [Fact]
    public async Task The_root_Node_is_immutable_here()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();

        Assert.Equal("root_node_immutable", (await FailureAsync(UpdateAsync(db, tree.Root, name: "Otro"))).Code);
    }

    // Escenario: mover a una carpeta con política más estricta
    [Fact]
    public async Task A_stricter_override_at_the_destination_asks_for_confirmation_with_5_affected_Versions()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var doc = await tree.AddAsync(fotos, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, doc, 8, 1);
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>().SetAsync(
                new NodeVersioningOverride(archivo.Id, VersioningPolicy.Create(true, 3, null), TreeDriver.Now, new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner)),
                CancellationToken.None);
        var before = await VersionsAndBlobsFingerprintAsync(db);

        var failure = await FailureAsync(UpdateAsync(db, fotos, parent: archivo));

        Assert.Equal("confirmation_required", failure.Code);
        Assert.Equal(5, failure.Extensions!["affectedVersions"]);
        Assert.Equal(tree.Root.Id, (await tree.GetAsync(fotos)).ParentId);

        await UpdateAsync(db, fotos, parent: archivo, confirm: true);

        Assert.Equal(archivo.Id, (await tree.GetAsync(fotos)).ParentId);
        Assert.Equal(before, await VersionsAndBlobsFingerprintAsync(db)); // the retention applies it later (0060)
    }

    [Fact]
    public async Task An_override_inside_the_moved_subtree_shields_its_Files_from_the_new_policy()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var propia = await tree.AddAsync(fotos, "Propia");
        var doc = await tree.AddAsync(propia, "doc.txt", NodeKind.File);
        await AddVersionsAsync(db, tree, doc, 8, 1);
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        var by = new PrincipalRef(PrincipalType.User, tree.Owner.Value, tree.Owner);
        await using (var scope = db.Scope())
        {
            var overrides = scope.ServiceProvider.GetRequiredService<INodeVersioningOverrideRepository>();
            await overrides.SetAsync(new NodeVersioningOverride(archivo.Id, VersioningPolicy.Create(true, 3, null), TreeDriver.Now, by), CancellationToken.None);
            await overrides.SetAsync(new NodeVersioningOverride(propia.Id, VersioningPolicy.Create(true, 20, null), TreeDriver.Now, by), CancellationToken.None);
        }

        await UpdateAsync(db, fotos, parent: archivo); // no confirmation: 'doc.txt' keeps the override of 'Propia'

        Assert.Equal(archivo.Id, (await tree.GetAsync(fotos)).ParentId);
    }

    // Escenario: mover a una carpeta que se envía a la papelera a la vez
    [Fact]
    public async Task Moving_into_a_folder_that_is_being_trashed_waits_and_ends_with_node_in_trash()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        var holds = Signal();
        var release = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && key.Equals(archivo.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                holds.TrySetResult();
                await release.Task;
            }
        };

        var trash = tree.TrashAsync(archivo);
        await Within(holds.Task);
        var move = UpdateAsync(db, fotos, parent: archivo);
        await Task.Delay(500);
        Assert.False(move.IsCompleted, "the move must wait for the lock of the Space");
        release.SetResult();

        await Within(trash);
        Assert.Equal("node_in_trash", (await FailureAsync(Within(move))).Code);
        Assert.Equal(tree.Root.Id, (await tree.GetAsync(fotos)).ParentId);
        Assert.Equal(NodeState.Active, (await tree.GetAsync(fotos)).State);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    [Fact]
    public async Task A_move_that_wins_the_race_with_the_trash_leaves_the_moved_folder_trashed_too()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var archivo = await tree.AddAsync(tree.Root, "Archivo");
        var holds = Signal();
        var release = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.ParentForInsert && key.Equals(archivo.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                holds.TrySetResult();
                await release.Task;
            }
        };

        var move = UpdateAsync(db, fotos, parent: archivo);
        await Within(holds.Task);
        var trash = tree.TrashAsync(archivo);
        await Task.Delay(500);
        Assert.False(trash.IsCompleted, "the trash must wait for the lock of the Space");
        release.SetResult();

        await Within(move);
        await Within(trash);
        var moved = await tree.GetAsync(fotos);
        Assert.Equal((archivo.Id, NodeState.Trashed), (moved.ParentId, moved.State)); // never an active folder under a trashed one
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    // Movimientos concurrentes en el mismo Espacio
    [Fact]
    public async Task Two_crossed_moves_A_into_B_and_B_into_A_end_with_one_move_and_one_invalid_move()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(tree.Root, "B");
        var holds = Signal();
        var release = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && key.Equals(a.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                holds.TrySetResult();
                await release.Task;
            }
        };

        var first = UpdateAsync(db, a, parent: b);
        await Within(holds.Task);
        var second = UpdateAsync(db, b, parent: a);
        await Task.Delay(500);
        Assert.False(second.IsCompleted);
        release.SetResult();

        await Within(first);
        Assert.Equal("invalid_move", (await FailureAsync(Within(second))).Code);
        Assert.Equal(b.Id, (await tree.GetAsync(a)).ParentId);
        Assert.Equal(tree.Root.Id, (await tree.GetAsync(b)).ParentId);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    [Fact]
    public async Task Two_simultaneous_moves_of_equal_names_into_the_same_folder_give_one_name_conflict()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var p = await tree.AddAsync(tree.Root, "P");
        var q = await tree.AddAsync(tree.Root, "Q");
        var x1 = await tree.AddAsync(p, "X");
        var x2 = await tree.AddAsync(q, "x");
        var target = await tree.AddAsync(tree.Root, "Destino");

        var outcomes = await Within(Task.WhenAll(Attempt(UpdateAsync(db, x1, parent: target)), Attempt(UpdateAsync(db, x2, parent: target))));

        Assert.Single(outcomes, e => e is null);
        Assert.Single(outcomes, e => e is NodeException { Code: "name_conflict" });
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    [Fact]
    public async Task A_move_does_not_cross_with_a_folder_being_created_in_the_destination()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var archivo = await tree.AddAsync(tree.Root, "Archivo");

        var results = await Within(Task.WhenAll(Enumerable.Range(0, 6).Select(i => Attempt(i % 2 == 0
            ? UpdateAsync(db, fotos, parent: archivo)
            : CreateFolderAsync(db, archivo, $"n{i}")))));

        Assert.All(results.Where(e => e is not null), e => Assert.IsNotType<StorageBusyException>(e));
        Assert.Equal(archivo.Id, (await tree.GetAsync(fotos)).ParentId);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    /// <summary>
    /// Inserts a child the way a use case does (FOR SHARE on the parent, Node, closure) but keeps the transaction open until
    /// <paramref name="release"/> completes, so a test can place a writer between the statements of another transaction.
    /// </summary>
    private static async Task<Node> InsertHeldAsync(StorageTestDatabase db, Node parent, string name, TaskCompletionSource<Node> inserted, Task release)
    {
        await using var scope = db.Scope();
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

    // Hallazgo 1 (revisión): una carpeta que nace mientras el movimiento espera el bloqueo del subárbol no puede quedar con la closure antigua.
    [Fact]
    public async Task A_folder_created_while_the_move_waits_for_the_subtree_lock_ends_up_below_the_new_ancestors()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");
        var destino = await tree.AddAsync(tree.Root, "Destino");
        var cInserted = new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eInserted = new TaskCompletionSource<Node>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseC = Signal();
        var moveDone = Signal();
        Task<Node>? creatingE = null;
        var fired = false;

        // Segment 1 of an ingestion path: C under B, still uncommitted, so the move's FOR NO KEY UPDATE on B has to wait for it.
        var creatingC = InsertHeldAsync(db, b, "C", cInserted, releaseC.Task);
        var c = await Within(cInserted.Task);
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.Subtree || fired || !key.Equals(a.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
                return;
            fired = true;
            // The move holds what it locked. Segment 2 (E under C) starts now: it is held back by the lock on C when C is part of the
            // subtree, and goes through, uncommitted while the closure is rewritten, when it is not.
            creatingE = InsertHeldAsync(db, c, "E", eInserted, moveDone.Task);
            await Task.Delay(1000);
        };

        var move = UpdateAsync(db, a, parent: destino);
        await Task.Delay(500);
        Assert.False(move.IsCompleted, "the move must wait for the folder being created under B");
        releaseC.SetResult();
        await Within(creatingC);
        await Within(move);
        moveDone.SetResult();
        var e = await Within(creatingE!);

        Assert.Equal(0, await ClosureMismatchesAsync(db));
        var path = (await tree.AncestorsAsync(e)).OrderByDescending(x => x.Depth).Select(x => x.Node).ToList();
        Assert.Equal([tree.Root.Id.Value, destino.Id.Value, a.Id.Value, b.Id.Value, c.Id.Value, e.Id.Value], path);
    }

    // Hallazgo 8 (revisión): un DeviceRoot dentro del subárbol tampoco puede acabar bajo otro DeviceRoot.
    [Fact]
    public async Task A_folder_that_contains_a_DeviceRoot_cannot_be_moved_below_another_DeviceRoot()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var movil = await tree.AddAsync(tree.Root, "Móvil", NodeKind.DeviceRoot);
        var carpeta = await tree.AddAsync(tree.Root, "Carpeta");
        await tree.AddAsync(carpeta, "Portátil", NodeKind.DeviceRoot);

        Assert.Equal("device_root_nesting", (await FailureAsync(UpdateAsync(db, carpeta, parent: movil))).Code);
        Assert.Equal(tree.Root.Id, (await tree.GetAsync(carpeta)).ParentId);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    // Hallazgo 8 (revisión): la altura del subárbol cuenta para max_depth_exceeded.
    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public async Task The_height_of_the_moved_subtree_counts_for_max_depth(int destinationDepth, bool allowed)
    {
        await using var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(_capture);
            services.AddSingleton<IStorageEventPublisher>(_capture);
            services.AddSingleton<IStorageSettings>(new FixedSettings(new StorageSettingsSnapshot
            {
                MaxNodeDepth = 16,
                TransactionRetry = new TransactionRetrySettings(1, TimeSpan.FromMilliseconds(10)),
            }));
        });
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var moved = await tree.AddAsync(tree.Root, "Alta");
        var leaf = moved;
        for (var i = 0; i < 6; i++) leaf = await tree.AddAsync(leaf, $"n{i}"); // height 6
        var destination = tree.Root;
        for (var i = 0; i < destinationDepth; i++) destination = await tree.AddAsync(destination, $"d{i}");

        if (allowed)
        {
            await UpdateAsync(db, moved, parent: destination);
            Assert.Equal(destination.Id, (await tree.GetAsync(moved)).ParentId);
        }
        else
        {
            Assert.Equal("max_depth_exceeded", (await FailureAsync(UpdateAsync(db, moved, parent: destination))).Code);
            Assert.Equal(tree.Root.Id, (await tree.GetAsync(moved)).ParentId);
        }
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    // Hallazgo 8 (revisión): closure de un subárbol de más de tres niveles.
    [Fact]
    public async Task Moving_a_subtree_of_five_levels_rewrites_every_closure_row()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var origen = await tree.AddAsync(tree.Root, "Origen");
        var top = await tree.AddAsync(origen, "L1");
        var chain = new List<Node> { top };
        for (var i = 2; i <= 5; i++) chain.Add(await tree.AddAsync(chain[^1], $"L{i}"));
        var file = await tree.AddAsync(chain[^1], "hoja.txt", NodeKind.File);
        await tree.AddAsync(chain[1], "lateral");
        var d1 = await tree.AddAsync(tree.Root, "D1");
        var d2 = await tree.AddAsync(d1, "D2");

        await UpdateAsync(db, top, parent: d2);

        var path = (await tree.AncestorsAsync(file)).OrderByDescending(a => a.Depth).Select(a => a.Node).ToList();
        Assert.Equal([tree.Root.Id.Value, d1.Id.Value, d2.Id.Value, .. chain.Select(n => n.Id.Value), file.Id.Value], path);
        Assert.Equal(0, await ClosureMismatchesAsync(db));
    }

    private static async Task CreateFolderAsync(StorageTestDatabase db, Node parent, string name)
    {
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<NodeUseCases>().CreateFolderAsync(Lucia, parent.Id.Value, name, null, CancellationToken.None);
    }

    private static async Task<Exception?> Attempt(Task task)
    {
        try
        {
            await task;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }
}
