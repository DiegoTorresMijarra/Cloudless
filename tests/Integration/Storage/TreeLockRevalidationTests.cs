using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Versions;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0178 (storage.md 12.11.1): an operation that takes the tree lock reads the <c>SpaceId</c> without a lock, takes the lock of that Space,
/// locks the Nodes and checks the <c>SpaceId</c> again; if it changed it goes back to the savepoint and retries. The Space "A" is the one of the
/// rig, "B" is a second one, and <see cref="TreeMoveHarness"/> plays the move between Spaces of 0143.
/// </summary>
public sealed class TreeLockRevalidationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class Authorization : IAuthorizationService
    {
        public string? DeniedAction { get; set; }

        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(action == DeniedAction
                ? new AuthorizationDecision.Denied(DenialReason.NotPermitted)
                : new AuthorizationDecision.Allowed(false));
    }

    private sealed class Audit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class Events : IStorageEventPublisher
    {
        public List<IStorageEvent> Published { get; } = [];

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            Published.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig(StorageTestDatabase db, string root, TreeDriver a, TreeDriver b) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public TreeDriver A { get; } = a;
        public TreeDriver B { get; } = b;
        public required Authorization Authorization { get; init; }
        public required Audit Audit { get; init; }
        public required Events Events { get; init; }

        /// <summary>Spaces whose tree lock was taken, in order.</summary>
        public List<Guid> TreeLocks { get; } = [];

        public Guid SpaceA => A.Space.Id.Value;
        public Guid SpaceB => B.Space.Id.Value;

        public Task MoveToBAsync(Node node) => TreeMoveHarness.MoveAsync(Db.ConnectionString, node.Id.Value, B.Root.Id.Value, SpaceB);
        public Task MoveToAAsync(Node node) => TreeMoveHarness.MoveAsync(Db.ConnectionString, node.Id.Value, A.Root.Id.Value, SpaceA);

        /// <summary>Records every tree lock and runs <paramref name="then"/> right after it, before the Nodes are locked.</summary>
        public void OnTreeLock(Func<int, Guid, Task>? then = null) => Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point != StorageLockPoints.Tree)
                return;
            var space = Guid.Parse(key);
            TreeLocks.Add(space);
            if (then is not null)
                await then(TreeLocks.Count, space);
        };

        public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider);
        }

        public Task InScopeAsync(Func<IServiceProvider, Task> action) => InScopeAsync(async sp =>
        {
            await action(sp);
            return 0;
        });

        public Task<int> CountAsync(string sql) => Db.ScalarAsync<int>($"SELECT count(*)::int FROM {sql}");

        public Task<Guid> SpaceOfAsync(Node node) => Db.ScalarAsync<Guid>($"SELECT \"SpaceId\" FROM storage.nodes WHERE \"Id\" = '{node.Id.Value}'");

        public Task<string> StateOfAsync(Node node) => Db.ScalarAsync<string>($"SELECT \"State\" FROM storage.nodes WHERE \"Id\" = '{node.Id.Value}'");

        public Task<long> UsageAsync(Guid space) => Db.ScalarAsync<long>(
            $"SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{space}'");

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

    private async Task<Rig> NewRigAsync(int? revalidationAttempts = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "tree-lock-" + Guid.NewGuid().ToString("N"));
        var authorization = new Authorization();
        var audit = new Audit();
        var events = new Events();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(authorization);
            services.AddSingleton<IAuditLog>(audit);
            services.AddSingleton<IStorageEventPublisher>(events);
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IIdentityQueries>(new CollectGarbageIntegrationTests.NoIdentity());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
            if (revalidationAttempts is { } attempts) // the last registration wins over the one of the fixture
                services.AddSingleton<IStorageSettings>(new FixedSettings(new StorageSettingsSnapshot
                {
                    TreeLockRevalidationAttempts = attempts,
                    TransactionRetry = new TransactionRetrySettings(3, TimeSpan.FromMilliseconds(10)),
                }));
        });
        var a = await new TreeDriver(db).CreateSpaceAsync("A");
        var b = await new TreeDriver(db).CreateSpaceAsync("B");
        return new Rig(db, root, a, b) { Authorization = authorization, Audit = audit, Events = events };
    }

    /// <summary>"Viajes/2024" in Space A.</summary>
    private static async Task<(Node Viajes, Node Year)> ViajesAsync(Rig rig)
    {
        var viajes = await rig.A.AddAsync(rig.A.Root, "Viajes");
        return (viajes, await rig.A.AddAsync(viajes, "2024"));
    }

    private static readonly Guid Phone = Guid.NewGuid();

    private static readonly DateTimeOffset Mtime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Node parent, string name, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = new CurrentPrincipal(PrincipalType.Device, Phone, rig.A.Owner.Value, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        return await rig.InScopeAsync(async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent.Id.Value, name, hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
    }

    private static Task TrashAsync(Rig rig, Node node) =>
        rig.InScopeAsync(sp => sp.GetRequiredService<NodeTrash>().TrashAsync(rig.A.OwnerPrincipal, node.Id.Value, null, CancellationToken.None));

    /// <summary>True if another session cannot take the tree lock of <paramref name="space"/> right now.</summary>
    private static async Task<bool> IsTreeLockHeldAsync(Rig rig, Guid space)
    {
        await using var connection = new NpgsqlConnection(rig.Db.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand($"SELECT pg_try_advisory_xact_lock(hashtextextended('storage:space:{space:D}', 0))", connection, transaction);
        return !(bool)(await command.ExecuteScalarAsync())!;
    }

    // Escenario: la papelera revalida el Espacio. Además, volver al savepoint libera el bloqueo de árbol de A.
    [Fact]
    public async Task The_trash_revalidates_the_Space_and_releases_the_lock_of_the_old_one()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        bool? heldOld = null, heldNew = null;
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
            if (n == 2)
                (heldOld, heldNew) = (await IsTreeLockHeldAsync(rig, rig.SpaceA), await IsTreeLockHeldAsync(rig, rig.SpaceB));
        });

        await TrashAsync(rig, year);

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.False(heldOld);
        Assert.True(heldNew);
        Assert.Equal("Trashed", await rig.StateOfAsync(year));
        Assert.Equal(rig.SpaceB, await rig.SpaceOfAsync(year));
        Assert.Equal(rig.SpaceB, Assert.Single(rig.Events.Published.OfType<NodeTrashed>()).SpaceId);
    }

    // El Espacio de antes pasa a Deleting después de que el Nodo saliera de él: la puerta de ese Espacio no debe tumbar la operación.
    [Fact]
    public async Task A_Node_that_left_a_Space_that_is_now_being_deleted_is_still_trashed()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        rig.OnTreeLock(async (n, _) =>
        {
            if (n != 1)
                return;
            await rig.MoveToBAsync(viajes);
            await rig.Db.ScalarAsync<Guid>($"UPDATE storage.spaces SET \"State\" = 'Deleting' WHERE \"Id\" = '{rig.SpaceA}' RETURNING \"Id\"");
        });

        await TrashAsync(rig, year);

        Assert.Equal("Trashed", await rig.StateOfAsync(year));
    }

    [Fact]
    public async Task TrashFileUnder_revalidates_the_Space()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        var file = await rig.A.AddAsync(year, "a.jpg", NodeKind.File);
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        var result = await rig.InScopeAsync(sp =>
            sp.GetRequiredService<NodeTrash>().TrashFileUnderAsync(rig.A.OwnerPrincipal, file.Id.Value, viajes.Id.Value, CancellationToken.None));

        Assert.Equal(new TrashFileResult.Trashed(file.Id.Value, 1), result);
        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal(rig.SpaceB, Assert.Single(rig.Events.Published.OfType<NodeTrashed>()).SpaceId);
    }

    [Fact]
    public async Task The_restore_revalidates_the_Space_of_the_trash_root_and_the_original_parent()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        await TrashAsync(rig, year);
        rig.Events.Published.Clear();
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        await rig.InScopeAsync(sp => sp.GetRequiredService<NodeTrash>().RestoreAsync(rig.A.OwnerPrincipal, year.Id.Value, null, null, CancellationToken.None));

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal("Active", await rig.StateOfAsync(year));
        Assert.Equal(rig.SpaceB, Assert.Single(rig.Events.Published.OfType<NodeRestored>()).SpaceId);
    }

    [Fact]
    public async Task The_move_within_a_Space_revalidates_origin_and_destination()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        var other = await rig.A.AddAsync(viajes, "Otros");
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        await rig.InScopeAsync(sp => sp.GetRequiredService<NodeMoves>()
            .UpdateAsync(rig.A.OwnerPrincipal, year.Id.Value, new UpdateNodeCommand(null, other.Id.Value), null, CancellationToken.None));

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal(other.Id, (await rig.A.GetAsync(year)).ParentId);
        Assert.Equal(rig.SpaceB, await rig.SpaceOfAsync(year));
    }

    [Fact]
    public async Task The_purge_revalidates_the_Space_and_discharges_the_current_counter()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, year, "a.jpg", "content"));
        await TrashAsync(rig, year);
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        await rig.InScopeAsync(sp => sp.GetRequiredService<PurgeTrash>().PurgeNodeAsync(rig.A.OwnerPrincipal, year.Id.Value, true, null, CancellationToken.None));

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal(0, await rig.CountAsync($"storage.nodes WHERE \"Id\" = '{year.Id.Value}'"));
        Assert.Equal(0, await rig.UsageAsync(rig.SpaceA));
        Assert.Equal(0, await rig.UsageAsync(rig.SpaceB));
    }

    [Fact]
    public async Task Emptying_a_trash_does_not_purge_a_root_that_left_the_Space()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        await TrashAsync(rig, year);
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        await rig.InScopeAsync(sp => sp.GetRequiredService<PurgeTrash>().EmptyAsync(rig.A.OwnerPrincipal, rig.SpaceA, true, null, CancellationToken.None));

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal(1, await rig.CountAsync($"storage.nodes WHERE \"Id\" = '{year.Id.Value}' AND \"PurgeStartedAt\" IS NULL"));
    }

    // La adaptadora informa del Espacio leído con las filas ya bloqueadas, que es al que se le descuentan los contadores.
    [Fact]
    public async Task A_later_purge_batch_reports_the_Space_read_after_locking()
    {
        await using var rig = await NewRigAsync();
        var (_, year) = await ViajesAsync(rig);
        await rig.A.AddAsync(year, "one");
        await rig.A.AddAsync(year, "two");
        await TrashAsync(rig, year);

        Task<PurgeResult> BatchAsync() => rig.InScopeAsync(sp => sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(
            ct => sp.GetRequiredService<INodeRepository>().PurgeTrashedSubtreeAsync(year.Id, 1, ct), CancellationToken.None));

        await BatchAsync();

        await using var mover = new NpgsqlConnection(rig.Db.ConnectionString);
        await mover.OpenAsync();
        await using var transaction = await mover.BeginTransactionAsync();
        await using (var update = new NpgsqlCommand($"UPDATE storage.nodes SET \"SpaceId\" = '{rig.SpaceB}' WHERE \"Id\" = '{year.Id.Value}'", mover, transaction))
            await update.ExecuteNonQueryAsync();

        var batch = BatchAsync();
        await WaitForAWaiterAsync(rig);
        await transaction.CommitAsync();

        Assert.Equal(rig.SpaceB, (await batch.WaitAsync(TimeSpan.FromSeconds(30))).Space.Value);
    }

    private static async Task WaitForAWaiterAsync(Rig rig)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await rig.Db.ScalarAsync<int>("SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    [Fact]
    public async Task A_versioning_override_revalidates_the_Space()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        rig.OnTreeLock(async (n, _) =>
        {
            if (n == 1)
                await rig.MoveToBAsync(viajes);
        });

        await rig.InScopeAsync(sp => sp.GetRequiredService<VersioningPolicies>()
            .SetOverrideAsync(rig.A.OwnerPrincipal, year.Id.Value, new SetVersioningCommand(true, 5, 30, Confirm: true), null, CancellationToken.None));

        Assert.Equal([rig.SpaceA, rig.SpaceB], rig.TreeLocks);
        Assert.Equal(rig.SpaceB.ToString(), Assert.Single(rig.Audit.Records).Details["spaceId"]);
    }

    // Escenario: un alta de Versión carga el contador del Espacio actual
    [Fact]
    public async Task A_new_Version_charges_the_counter_of_the_current_Space()
    {
        await using var rig = await NewRigAsync();
        var viajes = await rig.A.AddAsync(rig.A.Root, "Viajes");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, viajes, "a.jpg", "first"));
        var moved = false;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            // The Space row is locked and no Node yet: the File is about to be locked.
            if (point != StorageLockPoints.SpaceRow || moved)
                return;
            moved = true;
            await rig.MoveToBAsync(viajes);
        };

        var result = await CommitAsync(rig, viajes, "a.jpg", "second, longer");

        Assert.True(moved);
        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(0, await rig.UsageAsync(rig.SpaceA));
        Assert.Equal("first".Length + "second, longer".Length, await rig.UsageAsync(rig.SpaceB));
        var recomputed = await rig.InScopeAsync(sp => sp.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None));
        Assert.Equal((0, 0), (recomputed.Corrected, recomputed.Failed));
    }

    /// <summary>Before each attempt takes its Nodes, the harness takes them to the other Space.</summary>
    private static void KeepMoving(Rig rig, Node viajes) => rig.OnTreeLock((_, space) =>
        space == rig.SpaceA ? rig.MoveToBAsync(viajes) : rig.MoveToAAsync(viajes));

    // Escenario: error, el Espacio cambia en cada intento
    [Fact]
    public async Task A_Space_that_changes_on_every_attempt_is_storage_busy_and_nothing_changes()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        KeepMoving(rig, viajes);

        await Assert.ThrowsAsync<StorageBusyException>(() => TrashAsync(rig, year));

        Assert.Equal([rig.SpaceA, rig.SpaceB, rig.SpaceA], rig.TreeLocks);
        Assert.Equal("Active", await rig.StateOfAsync(year));
        Assert.Empty(rig.Audit.Records);
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task The_number_of_attempts_is_the_configured_one()
    {
        await using var rig = await NewRigAsync(revalidationAttempts: 1);
        var (viajes, year) = await ViajesAsync(rig);
        KeepMoving(rig, viajes);

        await Assert.ThrowsAsync<StorageBusyException>(() => TrashAsync(rig, year));

        Assert.Equal([rig.SpaceA], rig.TreeLocks);
    }

    [Fact]
    public async Task The_trash_facade_reports_Busy_when_the_attempts_are_exhausted()
    {
        await using var rig = await NewRigAsync();
        var (viajes, year) = await ViajesAsync(rig);
        KeepMoving(rig, viajes);

        var result = await rig.InScopeAsync(sp => sp.GetRequiredService<IStorageIngestion>().TrashAsync(rig.A.OwnerPrincipal, year.Id.Value, CancellationToken.None));

        Assert.IsType<TrashResult.Busy>(result);
        Assert.Equal("Active", await rig.StateOfAsync(year));
    }

    // Escenario: permiso denegado (antes de tomar ningún bloqueo)
    [Fact]
    public async Task Without_delete_the_trash_is_denied_before_any_lock()
    {
        await using var rig = await NewRigAsync();
        var (_, year) = await ViajesAsync(rig);
        rig.Authorization.DeniedAction = NodeActions.Delete;
        var points = new List<string>();
        rig.Db.Hook.OnLock = (point, _, _) =>
        {
            points.Add(point);
            return Task.CompletedTask;
        };
        var pablo = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

        var error = await Assert.ThrowsAsync<NodeException>(() => rig.InScopeAsync(sp =>
            sp.GetRequiredService<NodeTrash>().TrashAsync(pablo, year.Id.Value, null, CancellationToken.None)));

        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
        Assert.Empty(points);
        Assert.Equal("Active", await rig.StateOfAsync(year));
    }

    // La propiedad de PostgreSQL en la que se apoya el reintento.
    [Fact]
    public async Task Rolling_back_to_a_savepoint_releases_the_tree_lock_taken_after_it()
    {
        await using var rig = await NewRigAsync();

        await rig.InScopeAsync(async sp =>
        {
            var unitOfWork = sp.GetRequiredService<IStorageUnitOfWork>();
            var nodes = sp.GetRequiredService<INodeRepository>();
            await unitOfWork.ExecuteAsync(async ct =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.WithSavepointAsync<int>(async token =>
                {
                    await nodes.LockTreeAsync(rig.A.Space.Id, token);
                    Assert.True(await IsTreeLockHeldAsync(rig, rig.SpaceA));
                    throw new InvalidOperationException("back to the savepoint");
                }, ct));
                Assert.False(await IsTreeLockHeldAsync(rig, rig.SpaceA)); // the transaction is still open
                return 0;
            }, CancellationToken.None);
        });
    }
}
