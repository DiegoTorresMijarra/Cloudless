using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0068 on PostgreSQL: the deletion of a Space against the real locks (storage.md 6.4, 6.12). It covers the two resolved findings: N4 (a writer
/// that already started cannot add content to a Space that is being deleted: the state is checked under a <c>FOR SHARE</c> lock of the Space row, and the
/// transition takes <c>FOR NO KEY UPDATE</c>) and N5 (a Version that somebody else already deleted is not discounted again).
/// </summary>
public sealed class SpaceDeletionPersistenceTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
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

    /// <summary>Every user is an active user with role User.</summary>
    private sealed class ActiveUsers : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IdentityUserSummary?>(new IdentityUserSummary(userId, "user", "User", GlobalRole.User, IdentityUserStatus.Active, null));

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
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
        var root = Path.Combine(Path.GetTempPath(), "space-deletion-" + Guid.NewGuid().ToString("N"));
        var events = new RecordingEvents();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(new AllowAll());
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IStorageEventPublisher>(events);
            services.AddSingleton<IIdentityQueries>(new ActiveUsers());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        }, new TransactionRetrySettings(attempts, TimeSpan.FromMilliseconds(10)));
        return new Rig(db, root, await new TreeDriver(db).CreateSpaceAsync("Viajes"), events);
    }

    private static readonly DateTimeOffset Mtime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly Guid RootUser = Guid.NewGuid();

    private static CurrentPrincipal PhoneOf(TreeDriver tree) => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, Phone, tree.Owner.Value, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static CurrentPrincipal Superadmin => new(DeviceCloud.Identity.Contracts.PrincipalType.User, RootUser, RootUser, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string CodeOf(Exception error) =>
        (error.GetBaseException().GetType().GetProperty("Code")?.GetValue(error.GetBaseException()) as string) ?? error.GetBaseException().GetType().Name;

    private static async Task<T> InScopeAsync<T>(Rig rig, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = rig.Db.Scope();
        return await action(scope.ServiceProvider);
    }

    private static Task<CommitVersionResult> CommitAsync(Rig rig, Node parent, string name, string text, CurrentPrincipal? by = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var principal = by ?? PhoneOf(rig.Tree);
        return InScopeAsync(rig, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, CancellationToken.None);
            return await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(parent.Id.Value, name, hash, bytes.Length, Mtime, Phone), CancellationToken.None);
        });
    }

    private static Task DeleteAsync(Rig rig, string confirmName = "Viajes") => InScopeAsync(rig, async sp =>
    {
        await sp.GetRequiredService<SpaceDeletion>().DeleteAsync(Superadmin, rig.Tree.Space.Id.Value, confirmName, null, CancellationToken.None);
        return 0;
    });

    private static Task<SpaceDeletionResult> ProcessAsync(Rig rig, int batchSize = 500) => InScopeAsync(rig, sp =>
    {
        var s = sp.GetRequiredService<SpaceDeletion>();
        var sut = new SpaceDeletion(sp.GetRequiredService<ISpaceRepository>(), sp.GetRequiredService<INodeRepository>(), sp.GetRequiredService<ISpaceContentPurger>(),
            sp.GetRequiredService<IFileVersionRepository>(), sp.GetRequiredService<INodeVersioningOverrideRepository>(), sp.GetRequiredService<IBlobIndex>(),
            sp.GetRequiredService<IUsageCounterStore>(), sp.GetRequiredService<IUserQuotaRepository>(), sp.GetRequiredService<IStorageUnitOfWork>(),
            sp.GetRequiredService<IIdentityQueries>(), sp.GetRequiredService<StorageAdministrationGate>(), sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<IStorageEventPublisher>(),
            sp.GetRequiredService<IQuotaReservationRepository>(), sp.GetRequiredService<DeviceCloud.Storage.Application.Quota.QuotaReservationReleaser>(), sp.GetRequiredService<TimeProvider>()) { BatchSize = batchSize };
        _ = s;
        return sut.ProcessAsync(CancellationToken.None);
    });

    private static Task RestoreAsync(Rig rig, Node node) => InScopeAsync(rig, async sp =>
    {
        await sp.GetRequiredService<NodeTrash>().RestoreAsync(rig.Tree.OwnerPrincipal, node.Id.Value, null, null, CancellationToken.None);
        return 0;
    });

    private static Task<long> ScalarAsync(Rig rig, string sql) => rig.Db.ScalarAsync<long>(sql);

    private static Task<long> NodeCountAsync(Rig rig) => ScalarAsync(rig, "SELECT count(*) FROM storage.nodes");

    private static Task<long> VersionsAsync(Rig rig) => ScalarAsync(rig, "SELECT count(*) FROM storage.file_versions");

    private static Task<long> RefCountsAsync(Rig rig) => ScalarAsync(rig, "SELECT coalesce(sum(\"RefCount\"), 0)::bigint FROM storage.blobs");

    private static Task<long> SpacesAsync(Rig rig) => ScalarAsync(rig, "SELECT count(*) FROM storage.spaces");

    private static Task<long> UsageAsync(Rig rig, string scope) =>
        ScalarAsync(rig, $"SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = '{scope}'");

    private static async Task<Node> FolderWithFilesAsync(Rig rig, int files)
    {
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        for (var i = 0; i < files; i++)
            Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, $"f{i}.txt", $"content-{i}"));
        return folder;
    }

    /// <summary>What the incremental discounts left must equal a recount from the Versions (the check of every scenario).</summary>
    private static Task AssertUserCounterIsExactAsync(Rig rig, long expected) => InScopeAsync(rig, async sp =>
    {
        var counters = sp.GetRequiredService<IUsageCounterStore>();
        Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForUser(rig.Tree.Owner), CancellationToken.None)); // the recount finds no drift
        Assert.Equal(expected, await UsageAsync(rig, "User"));
        return 0;
    });

    // Escenario: eliminar un Espacio compartido con todo su contenido (purga en lotes, contadores, Espacio y raiz fuera, evento)
    [Fact]
    public async Task Deleting_a_shared_Space_purges_its_content_in_batches_and_removes_the_Space_its_root_and_its_counter()
    {
        await using var rig = await NewRigAsync();
        await FolderWithFilesAsync(rig, 7);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, rig.Tree.Root, "raiz.txt", "in the root"));
        Assert.True(await UsageAsync(rig, "Space") > 0);

        await DeleteAsync(rig);
        Assert.Equal(1L, await ScalarAsync(rig, "SELECT count(*) FROM storage.spaces WHERE \"State\" = 'Deleting'"));
        var result = await ProcessAsync(rig, batchSize: 3);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0, result.FailedSpaces);
        Assert.True(result.Batches >= 3);
        Assert.Equal(0L, await SpacesAsync(rig));
        Assert.Equal(0L, await NodeCountAsync(rig));
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.node_closure"));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.usage_counters WHERE \"ScopeType\" = 'Space'"));
        await AssertUserCounterIsExactAsync(rig, 0);
        Assert.Equal(8, rig.Events.Published.OfType<FileVersionPurged>().Where(e => e.Reason == FilePurgeReason.SpaceDeleted).Select(e => e.VersionId).Distinct().Count());
        Assert.Equal(rig.Tree.Space.Id.Value, Assert.Single(rig.Events.Published.OfType<SpaceDeleted>()).SpaceId);

        // A second pass finds nothing.
        Assert.Equal(0, (await ProcessAsync(rig)).SpacesCompleted);
    }

    // Escenario: interrupcion a mitad del borrado; la siguiente pasada reanuda sin descontar dos veces
    [Fact]
    public async Task A_deletion_interrupted_at_the_second_batch_resumes_and_the_counters_still_match_a_recount()
    {
        await using var rig = await NewRigAsync();
        await FolderWithFilesAsync(rig, 9);
        await DeleteAsync(rig);
        var tries = 0;
        rig.Db.Hook.OnLock = (point, _, _) =>
        {
            if (point == StorageLockPoints.PurgeBatch && Interlocked.Increment(ref tries) == 2)
                throw new InvalidOperationException("crash");
            return Task.CompletedTask;
        };

        var interrupted = await ProcessAsync(rig, batchSize: 3);

        Assert.Equal(1, interrupted.FailedSpaces);
        Assert.Equal(1L, await SpacesAsync(rig));
        var versionsLeft = await VersionsAsync(rig);
        Assert.InRange(versionsLeft, 1, 8);
        // What was discounted so far is exactly what left: the half-way state is consistent.
        await InScopeAsync(rig, async sp =>
        {
            var counters = sp.GetRequiredService<IUsageCounterStore>();
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForSpace(rig.Tree.Space.Id), CancellationToken.None)); // no drift
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForUser(rig.Tree.Owner), CancellationToken.None));
            return 0;
        });

        rig.Db.Hook.OnLock = null;
        var resumed = await ProcessAsync(rig, batchSize: 3);

        Assert.Equal(1, resumed.SpacesCompleted);
        Assert.Equal(0L, await SpacesAsync(rig));
        Assert.Equal(0L, await NodeCountAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        await AssertUserCounterIsExactAsync(rig, 0);
        Assert.Equal(9, rig.Events.Published.OfType<FileVersionPurged>().Select(e => e.VersionId).Distinct().Count());
        Assert.Equal(9, rig.Events.Published.OfType<FileVersionPurged>().Count()); // none announced twice
    }

    // Escenario (N4): un alta que ya tomo su bloqueo antes de la baja; la baja espera, y el alta no pierde su Version (la purga posterior la recoge)
    [Fact]
    public async Task A_commit_that_holds_the_Space_gate_makes_the_deletion_wait_and_its_Version_is_purged_afterwards()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var held = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.SpaceRow && held.TrySetResult())
                await release.Task;
        };
        var commit = CommitAsync(rig, folder, "nuevo.txt", "written while the deletion starts");
        await Within(held.Task);

        var delete = DeleteAsync(rig);
        await Task.Delay(700);
        Assert.False(delete.IsCompleted, "the transition to Deleting must wait for the writer that holds the Space row FOR SHARE"); // red without the gate
        release.SetResult();

        Assert.IsType<CommitVersionResult.Created>(await Within(commit));
        await Within(delete);
        rig.Db.Hook.OnLock = null;
        Assert.Equal(1L, await VersionsAsync(rig));
        var result = await ProcessAsync(rig);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        Assert.Equal(0L, await SpacesAsync(rig));
        await AssertUserCounterIsExactAsync(rig, 0);
    }

    // Escenario (N4): el alta llega despues de la baja: space_deleting y no queda nada que contar
    [Fact]
    public async Task A_commit_after_the_transition_is_refused_with_space_deleting_and_adds_nothing()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        await DeleteAsync(rig);

        var result = await CommitAsync(rig, folder, "tarde.txt", "too late");

        Assert.Equal("space_deleting", Assert.IsType<CommitVersionResult.Invalid>(result).Code);
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await UsageAsync(rig, "Space"));
    }

    // Escenario (N4): restaurar de la papelera cruzado con la baja del Espacio
    [Fact]
    public async Task A_restore_that_holds_the_Space_gate_finishes_before_the_deletion_and_a_restore_after_it_is_refused()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 3);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        var held = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.SpaceRow && held.TrySetResult())
                await release.Task;
        };
        var restore = RestoreAsync(rig, folder);
        await Within(held.Task);

        var delete = DeleteAsync(rig);
        await Task.Delay(700);
        Assert.False(delete.IsCompleted, "the deletion must wait for the restore that holds the Space"); // red without the gate
        release.SetResult();
        await Within(restore);
        await Within(delete);
        rig.Db.Hook.OnLock = null;

        // A new restore (the folder is now active again, so trash it first is impossible: Deleting refuses everything).
        var error = await Assert.ThrowsAnyAsync<Exception>(() => RestoreAsync(rig, folder));
        Assert.Contains(CodeOf(error), new[] { "space_deleting", "not_in_trash" });
        var result = await ProcessAsync(rig, batchSize: 2);
        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0L, await NodeCountAsync(rig));
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig));
        await AssertUserCounterIsExactAsync(rig, 0);
    }

    // Escenario (N4, restaurar despues de la baja): la carpeta sigue en la papelera y la restauracion se rechaza
    [Fact]
    public async Task A_restore_after_the_transition_is_refused_with_space_deleting()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 2);
        await rig.Tree.TrashWithUseCaseAsync(folder);
        await DeleteAsync(rig);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => RestoreAsync(rig, folder));

        Assert.Equal("space_deleting", CodeOf(error));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.nodes WHERE \"State\" = 'Active' AND \"Id\" = '" + folder.Id.Value + "'"));
        var result = await ProcessAsync(rig);
        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0L, await NodeCountAsync(rig));
        await AssertUserCounterIsExactAsync(rig, 0);
    }

    // Escenario (N5): una Version que otro escritor borro mientras el lote esperaba el bloqueo no se descuenta dos veces
    [Fact]
    public async Task A_Version_deleted_by_someone_else_while_the_batch_waited_for_its_lock_is_not_discounted_twice()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "first version"));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "second version, the current one"));
        var fileId = await rig.Db.ScalarAsync<Guid>("SELECT \"Id\" FROM storage.nodes WHERE \"Name\" = 'a.txt'");
        var oldHash = await rig.Db.ScalarAsync<string>($"SELECT \"BlobHash\" FROM storage.file_versions WHERE \"NodeId\" = '{fileId}' AND NOT \"IsCurrent\"");
        var oldSize = await ScalarAsync(rig, $"SELECT \"Size\" FROM storage.file_versions WHERE \"NodeId\" = '{fileId}' AND NOT \"IsCurrent\"");
        await DeleteAsync(rig);

        // Somebody (a retention) holds the File while the batch of the deletion picks it as a candidate and waits.
        await using var other = new NpgsqlConnection(rig.Db.ConnectionString);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await Exec(other, tx, $"SELECT 1 FROM storage.nodes WHERE \"Id\" = '{fileId}' FOR UPDATE");
        var deletion = ProcessAsync(rig, batchSize: 50);
        await Task.Delay(1000);
        Assert.False(deletion.IsCompleted, "the batch must wait for the row lock of the File");

        // What the retention does: delete the old Version and discount it, all in its transaction.
        await Exec(other, tx, $"DELETE FROM storage.file_versions WHERE \"NodeId\" = '{fileId}' AND NOT \"IsCurrent\"");
        await Exec(other, tx, $"UPDATE storage.usage_counters SET \"UsedBytes\" = \"UsedBytes\" - {oldSize}");
        await Exec(other, tx, $"UPDATE storage.blobs SET \"RefCount\" = \"RefCount\" - 1, \"OrphanedAt\" = now() WHERE \"Hash\" = '{oldHash}'");
        await tx.CommitAsync();

        var result = await Within(deletion);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(1, result.VersionsPurged); // only the current one: the old one was already gone
        Assert.Equal(0L, await VersionsAsync(rig));
        Assert.Equal(0L, await RefCountsAsync(rig)); // a double discount would leave -1
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.blobs WHERE \"RefCount\" < 0"));
        await AssertUserCounterIsExactAsync(rig, 0); // a double discount would leave a negative counter
    }

    private static async Task Exec(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync();
    }

    private static Task OverrideAsync(Rig rig, Node node) => rig.Db.ScalarAsync<long>($"""
        WITH inserted AS (
            INSERT INTO storage.node_versioning_overrides ("NodeId", "VersioningEnabled", "MaxVersions", "MaxAgeDays", "SetAt", "SetByType", "SetById", "SetByUserId")
            VALUES ('{node.Id.Value}', true, 3, 30, now(), 'User', '{rig.Tree.Owner.Value}', '{rig.Tree.Owner.Value}') RETURNING 1)
        SELECT count(*) FROM inserted
        """);

    // Revision 0068 (bloqueante): un Espacio con una politica propia en la raiz no se podia borrar nunca (FK de node_versioning_overrides)
    [Fact]
    public async Task A_Space_with_versioning_overrides_on_its_root_and_on_a_subfolder_is_deleted_completely()
    {
        await using var rig = await NewRigAsync();
        var folder = await FolderWithFilesAsync(rig, 2);
        await OverrideAsync(rig, rig.Tree.Root);
        await OverrideAsync(rig, folder);
        await DeleteAsync(rig);

        var result = await ProcessAsync(rig, batchSize: 2);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0, result.FailedSpaces);
        Assert.Equal(0L, await SpacesAsync(rig));
        Assert.Equal(0L, await NodeCountAsync(rig));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.node_versioning_overrides"));
        await AssertUserCounterIsExactAsync(rig, 0);
    }

    public enum Gated { Tree, ParentForInsert, ForUpdate, NodesInOrder }

    private static Task LockWith(Rig rig, Gated primitive) => InScopeAsync(rig, async sp =>
    {
        var nodes = sp.GetRequiredService<INodeRepository>();
        await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            switch (primitive)
            {
                case Gated.Tree: await nodes.LockTreeAsync(rig.Tree.Space.Id, ct); break;
                case Gated.ParentForInsert: await nodes.LockParentForInsertAsync(rig.Tree.Root.Id, ct); break;
                case Gated.ForUpdate: await nodes.LockForUpdateAsync(rig.Tree.Root.Id, ct); break;
                default: await nodes.LockNodesInOrderAsync([new NodeLockRequest(rig.Tree.Root.Id, NodeLockMode.Update)], ct); break;
            }
            return 0;
        }, CancellationToken.None);
        return 0;
    });

    // Revision 0068 (N4): cada primitiva que abre una escritura comprueba por si misma el estado del Espacio
    [Theory]
    [InlineData(Gated.Tree)]
    [InlineData(Gated.ParentForInsert)]
    [InlineData(Gated.ForUpdate)]
    [InlineData(Gated.NodesInOrder)]
    public async Task Each_write_lock_primitive_refuses_a_Space_that_is_Deleting_and_accepts_an_active_one(Gated primitive)
    {
        await using var rig = await NewRigAsync();
        await LockWith(rig, primitive); // control: an active Space is locked without any error
        await DeleteAsync(rig);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => LockWith(rig, primitive));

        Assert.Equal("space_deleting", CodeOf(error));
    }

    // Revision 0068: la baja se confirma mientras el alta espera la fila del Espacio; al entrar, el alta ve space_deleting
    [Fact]
    public async Task A_folder_creation_waiting_for_the_Space_row_is_refused_with_space_deleting_when_the_deletion_commits()
    {
        await using var rig = await NewRigAsync();
        var parent = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        await using var other = new NpgsqlConnection(rig.Db.ConnectionString);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await Exec(other, tx, $"SELECT 1 FROM storage.spaces WHERE \"Id\" = '{rig.Tree.Space.Id.Value}' FOR NO KEY UPDATE");
        await Exec(other, tx, $"UPDATE storage.spaces SET \"State\" = 'Deleting' WHERE \"Id\" = '{rig.Tree.Space.Id.Value}'");

        var writer = rig.Tree.AddAsync(parent, "dentro");
        await Task.Delay(700);
        Assert.False(writer.IsCompleted, "the writer must wait for the Space row that the deletion holds");
        await tx.CommitAsync();

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Within(writer));
        Assert.Equal("space_deleting", CodeOf(error));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'dentro'"));
    }

    // Revision 0068: el uso de cada autor baja exactamente lo que subio a ese Espacio, y el otro Espacio de un autor no se toca
    [Fact]
    public async Task Deleting_a_Space_with_Versions_of_two_authors_discounts_each_one_exactly_and_leaves_their_other_Space_intact()
    {
        await using var rig = await NewRigAsync();
        var second = await new TreeDriver(rig.Db).CreateSpaceAsync("Otro");
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var byOwner = PhoneOf(rig.Tree);
        var bySecond = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, Guid.NewGuid(), second.Owner.Value, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "o1.txt", "owner one", byOwner));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "o2.txt", "owner two longer", byOwner));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "s1.txt", "second author in the deleted Space", bySecond));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, second.Root, "s2.txt", "second author elsewhere", bySecond));
        var elsewhere = System.Text.Encoding.UTF8.GetByteCount("second author elsewhere");
        Assert.Equal(elsewhere + System.Text.Encoding.UTF8.GetByteCount("second author in the deleted Space"),
            await ScalarAsync(rig, $"SELECT \"UsedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{second.Owner.Value}'"));
        await DeleteAsync(rig);

        var result = await ProcessAsync(rig, batchSize: 2);

        Assert.Equal(1, result.SpacesCompleted);
        await InScopeAsync(rig, async sp =>
        {
            var counters = sp.GetRequiredService<IUsageCounterStore>();
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForUser(rig.Tree.Owner), CancellationToken.None));
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForUser(second.Owner), CancellationToken.None));
            Assert.Equal(0L, await counters.RecomputeAsync(UsageScope.ForSpace(second.Space.Id), CancellationToken.None));
            return 0;
        });
        Assert.Equal(0L, await ScalarAsync(rig, $"SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{rig.Tree.Owner.Value}'"));
        Assert.Equal(elsewhere, await ScalarAsync(rig, $"SELECT \"UsedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{second.Owner.Value}'"));
        Assert.Equal(elsewhere, await ScalarAsync(rig, $"SELECT \"UsedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{second.Space.Id.Value}'"));
        Assert.Equal(1L, await VersionsAsync(rig));
    }

    // Revision 0068: recalcular el contador de un Espacio que ya no existe no lo vuelve a crear
    [Fact]
    public async Task Recomputing_the_counter_of_a_Space_that_no_longer_exists_does_not_recreate_it()
    {
        await using var rig = await NewRigAsync();
        await FolderWithFilesAsync(rig, 1);
        await DeleteAsync(rig);
        Assert.Equal(1, (await ProcessAsync(rig)).SpacesCompleted);

        var drift = await InScopeAsync(rig, sp => sp.GetRequiredService<IUsageCounterStore>().RecomputeAsync(UsageScope.ForSpace(rig.Tree.Space.Id), CancellationToken.None));

        Assert.Equal(0L, drift);
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.usage_counters WHERE \"ScopeType\" = 'Space'"));
    }

    // Escenario: la retencion no toca un Espacio que se esta borrando (ni cuenta como fallo)
    [Fact]
    public async Task A_retention_pass_skips_a_Space_that_is_being_deleted()
    {
        await using var rig = await NewRigAsync();
        var folder = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "one"));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, folder, "a.txt", "two"));
        await DeleteAsync(rig);

        var run = await InScopeAsync(rig, sp => new DeviceCloud.Storage.Application.Maintenance.RunRetention(sp.GetRequiredService<INodeRepository>(),
            sp.GetRequiredService<ISpaceRepository>(), sp.GetRequiredService<IFileVersionRepository>(), sp.GetRequiredService<INodeVersioningOverrideRepository>(),
            sp.GetRequiredService<IBlobIndex>(), sp.GetRequiredService<IUsageCounterStore>(), sp.GetRequiredService<IUserQuotaRepository>(),
            sp.GetRequiredService<IStorageUnitOfWork>(), sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<IStorageEventPublisher>(),
            sp.GetRequiredService<TimeProvider>()).ExecuteAsync(CancellationToken.None));

        Assert.Equal(0, run.FailedBatches);
        Assert.Equal(0, run.VersionsPurged);
        Assert.Equal(2L, await VersionsAsync(rig));
        var result = await ProcessAsync(rig);
        Assert.Equal(1, result.SpacesCompleted);
        await AssertUserCounterIsExactAsync(rig, 0);
    }
}
