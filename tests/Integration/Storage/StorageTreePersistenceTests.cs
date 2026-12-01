using DeviceCloud.Host.Storage;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0044: Spaces, Nodes and NodeClosure in PostgreSQL, and the locking protocol of storage.md section 6.4.</summary>
public sealed class StorageTreePersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private const string ForcedDeadlock = "DO $$ BEGIN RAISE EXCEPTION 'forced' USING ERRCODE = '40P01'; END $$;";

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<T> Within<T>(Task<T> task, int seconds = 20) =>
        await task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task Within(Task task, int seconds = 20) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    // ---- schema --------------------------------------------------------------------------------------------------------------

    // Escenario: crear un Espacio con su raíz
    [Fact]
    public async Task A_Space_is_saved_with_its_root_and_the_closure_row_root_root_0()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();

        await using var scope = db.Scope();
        var space = await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().GetAsync(tree.Space.Id, CancellationToken.None);
        Assert.Equal(tree.Root.Id, space!.RootNodeId);
        Assert.Equal([(tree.Root.Id.Value, 0)], await tree.AncestorsAsync(tree.Root));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.node_closure"));
    }

    // Escenario: nombres duplicados entre Nodos activos
    [Fact]
    public async Task A_second_active_child_with_the_same_normalized_name_fails_with_name_conflict()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        await tree.AddAsync(tree.Root, "Fotos");

        var e = await Assert.ThrowsAsync<StorageDomainException>(() => tree.AddAsync(tree.Root, "FOTOS"));

        Assert.Equal(StorageErrorCodes.NameConflict, e.Code);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.nodes WHERE \"ParentId\" IS NOT NULL"));
    }

    // Escenario: un Nodo en la papelera no bloquea el nombre
    [Fact]
    public async Task A_trashed_child_does_not_block_its_name()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var first = await tree.AddAsync(tree.Root, "Fotos");
        await tree.TrashAsync(first);

        var second = await tree.AddAsync(tree.Root, "Fotos");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(NodeState.Trashed, (await tree.GetAsync(first)).State);
        Assert.Equal(NodeState.Active, (await tree.GetAsync(second)).State);
    }

    [Fact]
    public async Task A_Space_name_is_unique_and_a_user_has_one_personal_Space()
    {
        await using var db = await fixture.CreateAsync();
        await new TreeDriver(db).CreateSpaceAsync("Familia");
        var other = new TreeDriver(db);
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("FAMILIA"), SpaceKind.Shared, other.Owner, null, null, 30, TreeDriver.Now);

        await using var scope = db.Scope();
        var e = await Assert.ThrowsAsync<StorageDomainException>(() =>
            scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None));

        Assert.Equal(StorageErrorCodes.SpaceNameTaken, e.Code);
        Assert.Equal(0L, await db.ScalarAsync<long>($"SELECT count(*) FROM storage.nodes WHERE \"Id\" = '{root.Id.Value}'"));
    }

    // ---- move ----------------------------------------------------------------------------------------------------------------

    // Escenario: mover reescribe la clausura
    [Fact]
    public async Task Moving_B_under_D_rewrites_the_closure_of_its_subtree()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");
        var c = await tree.AddAsync(b, "C");
        var d = await tree.AddAsync(tree.Root, "D");

        await tree.MoveAsync(b, d);

        Assert.Equal([(c.Id.Value, 0), (b.Id.Value, 1), (d.Id.Value, 2), (tree.Root.Id.Value, 3)], await tree.AncestorsAsync(c));
        Assert.DoesNotContain(await tree.AncestorsAsync(c), x => x.Node == a.Id.Value);
        Assert.Equal(d.Id, (await tree.GetAsync(b)).ParentId);
        Assert.Empty(await ClosureMismatchesAsync(db));
    }

    [Fact]
    public async Task Moving_a_Node_into_its_own_subtree_fails_with_invalid_move()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");

        var e = await Assert.ThrowsAsync<StorageDomainException>(() => tree.MoveAsync(a, b));

        Assert.Equal(StorageErrorCodes.InvalidMove, e.Code);
        Assert.Empty(await ClosureMismatchesAsync(db));
    }

    // Escenario: movimientos cruzados concurrentes
    [Fact]
    public async Task Crossed_concurrent_moves_finish_one_and_fail_the_other_with_invalid_move_and_no_cycle()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var x = await tree.AddAsync(tree.Root, "X");
        var y = await tree.AddAsync(tree.Root, "Y");

        var results = await Within(Task.WhenAll(Attempt(tree.MoveAsync(x, y)), Attempt(tree.MoveAsync(y, x))));

        Assert.Single(results, r => r is null);
        var failure = Assert.Single(results, r => r is not null);
        Assert.Equal(StorageErrorCodes.InvalidMove, Assert.IsType<StorageDomainException>(failure).Code);
        Assert.Empty(await ClosureMismatchesAsync(db));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.nodes WHERE \"ParentId\" IN (SELECT \"Id\" FROM storage.nodes WHERE \"ParentId\" = (SELECT \"Id\" FROM storage.nodes WHERE \"ParentId\" IS NULL))"));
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

    // ---- optimistic concurrency ----------------------------------------------------------------------------------------------

    // Escenario: conflicto de concurrencia optimista
    [Fact]
    public async Task Two_loads_of_a_Space_that_both_update_it_make_the_second_fail()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        await using var first = db.Scope();
        await using var second = db.Scope();
        var repo1 = first.ServiceProvider.GetRequiredService<ISpaceRepository>();
        var repo2 = second.ServiceProvider.GetRequiredService<ISpaceRepository>();
        var s1 = (await repo1.GetAsync(tree.Space.Id, CancellationToken.None))!;
        var s2 = (await repo2.GetAsync(tree.Space.Id, CancellationToken.None))!;

        await repo1.UpdateAsync(Touch(s1, 1), CancellationToken.None);

        await Assert.ThrowsAsync<StorageConcurrencyException>(() => repo2.UpdateAsync(Touch(s2, 2), CancellationToken.None));
    }

    private static Space Touch(Space s, int minutes) => Space.Rehydrate(s.Id, s.Name, s.Kind, s.OwnerUserId, s.CreatedByUserId, s.RootNodeId,
        s.QuotaBytes, s.TrashDays, s.Versioning, s.State, s.OwnerInactiveSince, s.CreatedAt, s.UpdatedAt.AddMinutes(minutes));

    // ---- trash and insert ----------------------------------------------------------------------------------------------------

    // Escenario: un hijo confirmado mientras se espera el bloqueo de la papelera
    [Fact]
    public async Task A_child_committed_while_the_trash_waits_for_its_lock_is_trashed_too()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var inserted = Signal();
        var release = Signal();

        var a = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var parent = (await nodes.LockParentForInsertAsync(fotos.Id, ct))!;
                var child = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create("Nueva"), parent, [], TreeDriver.MaxDepth, null, TreeDriver.Now);
                await nodes.AddAsync(child, ct);
                inserted.SetResult();
                await release.Task;
                return child;
            }, CancellationToken.None);
        });
        await Within(inserted.Task);

        var b = tree.TrashAsync(fotos);
        await Task.Delay(500);
        Assert.False(b.IsCompleted, "the trash must wait for the transaction that holds FOR SHARE on the parent");
        release.SetResult();
        var child = await Within(a);
        await Within(b);

        var stored = await tree.GetAsync(child);
        Assert.Equal(NodeState.Trashed, stored.State);
        Assert.Equal(fotos.Id, stored.TrashRootId);
    }

    // Escenario: insertar bajo un padre que se acaba de enviar a la papelera
    [Fact]
    public async Task Inserting_under_a_parent_that_was_just_trashed_waits_and_fails_with_node_in_trash()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");
        var trashed = Signal();
        var release = Signal();

        var b = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(tree.Space.Id, ct);
                await nodes.LockSubtreeForUpdateAsync(fotos.Id, ct);
                await nodes.TrashSubtreeAsync(fotos.Id, PrincipalRef.ForUser(tree.Owner), TreeDriver.Now, ct);
                trashed.SetResult();
                await release.Task;
                return 0;
            }, CancellationToken.None);
        });
        await Within(trashed.Task);

        var a = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>()
                .ExecuteAsync(ct => nodes.LockParentForInsertAsync(fotos.Id, ct), CancellationToken.None);
        });
        await Task.Delay(500);
        Assert.False(a.IsCompleted, "the insert must wait for the uncommitted trash");
        release.SetResult();
        await Within(b);

        var e = await Assert.ThrowsAsync<StorageDomainException>(() => Within(a));
        Assert.Equal(StorageErrorCodes.NodeInTrash, e.Code);
    }

    // ---- lock order and N1 ---------------------------------------------------------------------------------------------------

    // Escenario: sin interbloqueo entre el bloqueo ordenado de dos Nodos y el bloqueo de un subárbol
    [Fact]
    public async Task Ordered_locking_of_two_Nodes_and_a_subtree_lock_do_not_deadlock_when_the_File_has_the_lower_Id()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        NodeId fileId, folderId;
        do
        {
            fileId = NodeId.New();
            folderId = NodeId.New();
        } while (string.CompareOrdinal(fileId.Value.ToString("D"), folderId.Value.ToString("D")) >= 0);
        var p = await tree.AddAsync(tree.Root, "P", NodeKind.Folder, folderId);
        var f = await tree.AddAsync(p, "f.txt", NodeKind.File, fileId);

        var firstLocked = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.OrderedNode || key != f.Id.Value.ToString("D")) return;
            firstLocked.TrySetResult();
            await Task.Delay(700); // the subtree lock arrives while this transaction holds the File
        };

        var one = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                // Asked as P then F: the repository sorts them, so F (the lower Id) is locked first.
                await nodes.LockNodesInOrderAsync([new(p.Id, NodeLockMode.Share), new(f.Id, NodeLockMode.Update)], ct);
                return 0;
            }, CancellationToken.None);
        });
        await Within(firstLocked.Task);
        var two = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockSubtreeForUpdateAsync(p.Id, ct);
                return 0;
            }, CancellationToken.None);
        });

        await Within(Task.WhenAll(one, two)); // a 40P01 would be retried, so also count the aborted transactions
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT coalesce(sum(deadlocks), 0)::bigint FROM pg_stat_database WHERE datname = current_database()"));
    }

    // N1 (storage.md section 6.14): the implicit FOR KEY SHARE of the foreign keys against the exclusive lock of the trash.
    [Theory]
    [InlineData("FOR UPDATE", true)]
    [InlineData("FOR NO KEY UPDATE", false)]
    public async Task N1_a_concurrent_child_insert_against_a_subtree_lock_deadlocks_only_with_FOR_UPDATE(string mode, bool deadlocks)
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");

        await using var locker = new NpgsqlConnection(db.ConnectionString);
        await locker.OpenAsync();
        await using var tx = await locker.BeginTransactionAsync();
        await Exec(locker, $"SELECT 1 FROM storage.nodes WHERE \"Id\" = '{a.Id.Value}' {mode}");

        // The insert of a child of B takes KEY SHARE on B (its foreign key) and then on A (its closure row (A, Z)).
        var insert = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await using var itx = await ctx.Database.BeginTransactionAsync();
            var child = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create("Z"), b, [a, tree.Root], TreeDriver.MaxDepth, null, TreeDriver.Now);
            await nodes.AddAsync(child, CancellationToken.None);
            await itx.CommitAsync();
        });
        await Task.Delay(500);

        Exception? lockerFailure = null;
        try
        {
            await Exec(locker, $"SELECT 1 FROM storage.nodes WHERE \"Id\" = '{b.Id.Value}' {mode}");
            await tx.CommitAsync();
        }
        catch (PostgresException e)
        {
            lockerFailure = e;
        }
        var insertFailure = await Attempt(Within(insert));

        var failures = new[] { lockerFailure, insertFailure }.Where(f => f is not null).ToList();
        if (deadlocks)
            Assert.Contains(failures, f => SqlStateOf(f) == PostgresErrorCodes.DeadlockDetected);
        else
            Assert.Empty(failures);
    }

    private static string? SqlStateOf(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException pg) return pg.SqlState;
        return null;
    }

    private static async Task Exec(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // ---- retries -------------------------------------------------------------------------------------------------------------

    // Escenario: interbloqueo forzado y reintento
    [Fact]
    public async Task A_deadlock_is_aborted_by_PostgreSQL_and_the_unit_of_work_repeats_it()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var x = await tree.AddAsync(tree.Root, "X");
        var y = await tree.AddAsync(tree.Root, "Y");
        var attempts = 0;
        var mineLocked = Signal();
        var otherLocked = Signal();

        async Task Tx(Node first, Node second, TaskCompletionSource mine, TaskCompletionSource other)
        {
            var local = 0;
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                Interlocked.Increment(ref attempts);
                await nodes.LockForUpdateAsync(first.Id, ct);
                if (++local == 1)
                {
                    mine.TrySetResult();
                    await Task.WhenAny(other.Task, Task.Delay(5000, ct));
                }
                await nodes.LockForUpdateAsync(second.Id, ct); // reverse order in the other transaction: deadlock on the first attempt
                return 0;
            }, CancellationToken.None);
        }

        await Within(Task.WhenAll(Tx(x, y, mineLocked, otherLocked), Tx(y, x, otherLocked, mineLocked)));

        Assert.Equal(3, attempts); // two first attempts and one repetition of the victim
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT coalesce(sum(deadlocks), 0)::bigint FROM pg_stat_database WHERE datname = current_database()"));
    }

    // Escenario: reintentos agotados
    [Fact]
    public async Task When_every_attempt_fails_with_40P01_the_unit_of_work_throws_StorageBusyException_and_the_endpoint_answers_503()
    {
        await using var db = await fixture.CreateAsync(retry: new TransactionRetrySettings(3, TimeSpan.FromMilliseconds(10)));
        var attempts = 0;

        await using var scope = db.Scope();
        var uow = scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>();
        var context = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        await Assert.ThrowsAsync<StorageBusyException>(() => uow.ExecuteAsync<int>(async ct =>
        {
            attempts++;
            await context.Database.ExecuteSqlRawAsync(ForcedDeadlock, ct);
            return 0;
        }, CancellationToken.None));
        Assert.Equal(3, attempts);

        // The same failure behind an endpoint: 503 storage_busy with Retry-After.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IStorageSettings>(new FixedSettings(new StorageSettingsSnapshot
        {
            TransactionRetry = new TransactionRetrySettings(2, TimeSpan.FromMilliseconds(10)),
        }));
        builder.Services.AddStoragePersistence(o => o.ConnectionString = db.ConnectionString);
        await using var app = builder.Build();
        app.UseStorageBusyMapping();
        app.MapGet("/test/busy", async (IStorageUnitOfWork unit, StorageDbContext ctx) =>
            await unit.ExecuteAsync<int>(async ct =>
            {
                await ctx.Database.ExecuteSqlRawAsync(ForcedDeadlock, ct);
                return 0;
            }, CancellationToken.None));
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/test/busy");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
        Assert.Contains("storage_busy", await response.Content.ReadAsStringAsync());
    }

    // ---- listings ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Children_are_listed_in_ordinal_order_with_a_keyset_cursor_and_trashed_ones_are_skipped()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        foreach (var name in new[] { "c", "a", "d", "b", "e" })
            await tree.AddAsync(tree.Root, name);
        await tree.TrashAsync((await TryFind(db, tree.Root, "d"))!);

        await using var scope = db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        var page1 = await nodes.ListChildrenAsync(tree.Root.Id, new ChildrenQuery(2), CancellationToken.None);
        var page2 = await nodes.ListChildrenAsync(tree.Root.Id, new ChildrenQuery(2, page1.NextCursor), CancellationToken.None);

        Assert.Equal(["A", "B"], page1.Items.Select(i => i.Name.Value.ToUpperInvariant()));
        Assert.Equal(["C", "E"], page2.Items.Select(i => i.Name.Value.ToUpperInvariant()));
        Assert.Null(page2.NextCursor);
    }

    private static async Task<Node?> TryFind(StorageTestDatabase db, Node parent, string name)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<INodeRepository>()
            .FindActiveChildAsync(parent.Id, NodeName.Create(name).NormalizedName, CancellationToken.None);
    }

    [Fact]
    public async Task Restoring_a_trash_root_brings_back_its_subtree_and_the_trash_lists_only_roots()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");
        await tree.TrashAsync(a);

        await using (var scope = db.Scope())
        {
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            var trash = await nodes.ListTrashAsync(tree.Space.Id, new TrashQuery(10), CancellationToken.None);
            Assert.Equal([a.Id], trash.Items.Select(i => i.Id));
            var changed = await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(tree.Space.Id, ct);
                await nodes.LockSubtreeForUpdateAsync(a.Id, ct);
                return await nodes.RestoreSubtreeAsync(a.Id, tree.Root.Id, a.Name, ct);
            }, CancellationToken.None);
            Assert.Equal(2, changed);
        }

        Assert.Equal(NodeState.Active, (await tree.GetAsync(b)).State);
        Assert.Null((await tree.GetAsync(a)).TrashRootId);
        Assert.Empty(await ClosureMismatchesAsync(db));
    }

    [Fact]
    public async Task Purge_deletes_a_trashed_subtree_in_batches_leaves_first_and_marks_PurgeStartedAt()
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A");
        var b = await tree.AddAsync(a, "B");
        var c = await tree.AddAsync(b, "C");
        await tree.AddAsync(b, "D");
        await tree.TrashAsync(a);

        var deleted = new List<int>();
        var rootDeleted = false;
        for (var i = 0; i < 10 && !rootDeleted; i++)
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            var result = await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(tree.Space.Id, ct);
                return await nodes.PurgeTrashedSubtreeAsync(a.Id, 2, ct);
            }, CancellationToken.None);
            deleted.Add(result.NodesDeleted);
            rootDeleted = result.RootDeleted;
            if (!rootDeleted)
                Assert.NotNull((await tree.GetAsync(a)).PurgeStartedAt);
        }

        Assert.Equal([2, 2], deleted); // C and D, then B and A
        Assert.Null(await tree.GetAsync(c));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM storage.nodes"));
        Assert.Empty(await ClosureMismatchesAsync(db));
    }

    // ---- property ------------------------------------------------------------------------------------------------------------

    // Dominio (propiedad): tras una secuencia aleatoria de crear y mover, NodeClosure coincide con la calculada desde ParentId.
    [Theory]
    [InlineData(20261201)]
    [InlineData(7)]
    [InlineData(424242)]
    public async Task After_a_random_sequence_of_creates_and_moves_the_closure_matches_ParentId(int seed)
    {
        await using var db = await fixture.CreateAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var random = new Random(seed);
        var folders = new List<Node> { tree.Root };
        var counter = 0;

        for (var step = 0; step < 40; step++)
        {
            if (folders.Count > 2 && random.Next(3) == 0)
            {
                var node = folders[random.Next(1, folders.Count)];
                var target = folders[random.Next(folders.Count)];
                try
                {
                    await tree.MoveAsync(node, target, $"m{++counter}");
                }
                catch (StorageDomainException e) when (e.Code == StorageErrorCodes.InvalidMove)
                {
                    // the target was inside the subtree: nothing may have changed
                }
            }
            else
            {
                folders.Add(await tree.AddAsync(folders[random.Next(folders.Count)], $"n{++counter}"));
            }
        }

        Assert.Empty(await ClosureMismatchesAsync(db));
    }

    /// <summary>Differences between the stored closure and the one computed from <c>ParentId</c> (empty when they match).</summary>
    private static async Task<IReadOnlyList<string>> ClosureMismatchesAsync(StorageTestDatabase db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        var parents = new Dictionary<Guid, Guid?>();
        await using (var command = new NpgsqlCommand("SELECT \"Id\", \"ParentId\" FROM storage.nodes", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                parents[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);

        var expected = new HashSet<(Guid, Guid, int)>();
        foreach (var id in parents.Keys)
        {
            var depth = 0;
            for (Guid? cursor = id; cursor is { } c; cursor = parents[c], depth++)
                expected.Add((c, id, depth));
        }

        var actual = new HashSet<(Guid, Guid, int)>();
        await using (var command = new NpgsqlCommand("SELECT \"AncestorId\", \"DescendantId\", \"Depth\" FROM storage.node_closure", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                actual.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2)));

        return expected.Except(actual).Select(x => $"missing {x}").Concat(actual.Except(expected).Select(x => $"extra {x}")).ToList();
    }
}
