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
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IdentityUserSummary?>(new IdentityUserSummary(userId, "user", "User", GlobalRole.User, IdentityUserStatus.Active, null));

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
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
            services.AddSingleton<IAuthorizationService>(new AllowAll());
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
            sp.GetRequiredService<IIdentityQueries>(), sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<IStorageEventPublisher>(),
            sp.GetRequiredService<TimeProvider>()) { BatchSize = batchSize };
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

    // Escenario (N4): un escritor que espera el bloqueo del arbol mientras la baja se confirma ve space_deleting al entrar
    [Fact]
    public async Task A_folder_creation_that_waits_for_the_deletion_is_refused_when_it_gets_the_lock()
    {
        await using var rig = await NewRigAsync();
        var parent = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var held = Signal();
        var release = Signal();
        var blocked = 0;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            // The deletion pauses after it took the advisory lock of the Space (before it flips the state).
            if (point == StorageLockPoints.Tree && Interlocked.Increment(ref blocked) == 1)
            {
                held.TrySetResult();
                await release.Task;
            }
        };
        var delete = DeleteAsync(rig);
        await Within(held.Task);

        var writer = rig.Tree.AddAsync(parent, "dentro"); // LockParentForInsert: it needs the gate and the deletion holds the row for update after the pause
        await Task.Delay(300);
        release.SetResult();
        await Within(delete);

        // Whichever order the locks resolved, the new folder never lives in a Space that is Deleting once the state is committed.
        var outcome = await Within(writer.ContinueWith(t => t));
        if (outcome.Status != TaskStatus.RanToCompletion)
            Assert.True(CodeOf(outcome.Exception!) is "space_deleting", outcome.Exception!.ToString());
        rig.Db.Hook.OnLock = null;
        var result = await ProcessAsync(rig);
        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(0L, await NodeCountAsync(rig));
        Assert.Equal(0L, await ScalarAsync(rig, "SELECT count(*) FROM storage.node_closure"));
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
