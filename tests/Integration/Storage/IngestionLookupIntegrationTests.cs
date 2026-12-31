using System.Diagnostics;
using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0103 on PostgreSQL (ADR-0017, integration layer): path lookup in one query, blob linkability by possession (with its index), the trash scoped
/// to an ancestor under the lock protocol of storage.md 6.4, and the count of active Files.
/// </summary>
public sealed class IngestionLookupIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class Authorization(HashSet<Guid> denied) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(denied.Contains(nodeId) ? new AuthorizationDecision.Denied(DenialReason.NodeNotFound) : new AuthorizationDecision.Allowed(false));
    }

    private sealed class NoIdentity : IIdentityQueries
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

    private sealed class FixedAuthorizationSettings : DeviceCloud.Authorization.Application.Ports.IAuthorizationSettings
    {
        public DeviceCloud.Authorization.Application.Settings.AuthorizationSettingsSnapshot Current { get; } = new();
    }

    private sealed class CapturingAudit(List<AuditRecord> records) : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (records)
                records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class NullEvents : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Rig(StorageTestDatabase db, string root, List<AuditRecord> audit) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public List<AuditRecord> Audit { get; } = audit;
        public TreeDriver Tree { get; set; } = null!;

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

    private static readonly Guid Lucia = Guid.NewGuid();
    private static readonly Guid Pedro = Guid.NewGuid();
    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly DateTimeOffset T10 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private async Task<Rig> NewRigAsync(bool realAuthorization = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "ingestion-lookup-" + Guid.NewGuid().ToString("N"));
        var audit = new List<AuditRecord>();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            if (realAuthorization)
            {
                services.AddSingleton<IIdentityQueries>(new NoIdentity());
                services.AddScoped<IAuthorizationService>(sp => new DeviceCloud.Authorization.Application.AuthorizationService(
                    sp.GetRequiredService<IStorageQueries>(), sp.GetRequiredService<IIdentityQueries>(), null!, null!, null!, null!,
                    new FixedAuthorizationSettings(), new DeviceCloud.Authorization.Application.AuthorizationRequestCache(),
                    sp.GetRequiredService<IAuditLog>(), TimeProvider.System, []));
            }
            else
                services.AddSingleton<IAuthorizationService>(new Authorization([]));
            services.AddSingleton<IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(new CapturingAudit(audit));
            services.AddSingleton<IStorageEventPublisher>(new NullEvents());
            services.AddSingleton<IBlobStore>(new FileSystemBlobStore(root));
        });
        var rig = new Rig(db, root, audit);
        rig.Tree = await new TreeDriver(db).CreateSpaceAsync();
        return rig;
    }

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static CurrentPrincipal DeviceOf(Guid user, Guid device) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.Device, device, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Guid parent, string name, string content, Guid? user = null, Guid? device = null, CurrentPrincipal? principal = null)
    {
        var bytes = Bytes(content);
        await using var scope = rig.Db.Scope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        await ingestion.StoreBlobAsync(Sha(bytes), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
        var d = device ?? Phone;
        return await ingestion.CommitVersionAsync(principal ?? DeviceOf(user ?? Lucia, d), new CommitVersionRequest(parent, name, Sha(bytes), bytes.Length, T10, d), CancellationToken.None);
    }

    private static async Task<T> WithIngestionAsync<T>(Rig rig, Func<IStorageIngestion, Task<T>> action)
    {
        await using var scope = rig.Db.Scope();
        return await action(scope.ServiceProvider.GetRequiredService<IStorageIngestion>());
    }

    private static Task<TrashFileResult> TrashUnderAsync(Rig rig, Guid file, Guid ancestor, CurrentPrincipal? principal = null) =>
        WithIngestionAsync(rig, i => i.TrashFileUnderAsync(principal ?? rig.Tree.OwnerPrincipal, file, ancestor, CancellationToken.None));

    private static Guid FileId(CommitVersionResult result) => Assert.IsType<CommitVersionResult.Created>(result).NodeId;

    private static Task<string> StateOfAsync(Rig rig, Guid node) => rig.Db.ScalarAsync<string>($"SELECT \"State\" FROM storage.nodes WHERE \"Id\" = '{node}'");

    private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30));

    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromSeconds(30));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Escenario: consultar 1000 rutas de una vez
    [Fact]
    public async Task A_thousand_paths_are_resolved_in_order_with_the_current_version_of_each_File()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        var a = FileId(await CommitAsync(rig, year.Id.Value, "a.jpg", "first"));
        await CommitAsync(rig, year.Id.Value, "a.jpg", "second"); // supersedes the first
        var b = FileId(await CommitAsync(rig, fotos.Id.Value, "b.jpg", "bee"));
        var paths = Enumerable.Range(0, 1000).Select(i => $"nothing/{i}.jpg").ToList();
        paths[0] = "2026/a.jpg";
        paths[500] = "B.JPG";
        paths[999] = "2026";

        var watch = Stopwatch.StartNew();
        var result = await WithIngestionAsync(rig, i => i.GetCurrentFilesAsync(fotos.Id.Value, paths, CancellationToken.None));
        watch.Stop();

        Assert.Equal(1000, result.Count);
        var first = Assert.IsType<PathLookup.File>(result[0]);
        Assert.Equal(a, first.NodeId);
        Assert.Equal(Sha(Bytes("second")), first.Sha256);
        Assert.Equal(6, first.Size);
        Assert.Equal(b, Assert.IsType<PathLookup.File>(result[500]).NodeId);
        Assert.Equal("Folder", Assert.IsType<PathLookup.NotAFile>(result[999]).Kind);
        Assert.Equal(997, result.Count(r => r is PathLookup.Missing));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"1000 paths took {watch.Elapsed}");
    }

    [Fact]
    public async Task A_trashed_File_is_Missing_and_a_renamed_one_answers_to_its_new_name()
    {
        await using var rig = await NewRigAsync();
        var gone = FileId(await CommitAsync(rig, rig.Tree.Root.Id.Value, "gone.txt", "gone"));
        var kept = FileId(await CommitAsync(rig, rig.Tree.Root.Id.Value, "kept.txt", "kept"));
        await TrashUnderAsync(rig, gone, rig.Tree.Root.Id.Value);

        var result = await WithIngestionAsync(rig, i => i.GetCurrentFilesAsync(rig.Tree.Root.Id.Value, ["gone.txt", "kept.txt"], CancellationToken.None));

        Assert.IsType<PathLookup.Missing>(result[0]);
        Assert.Equal(kept, Assert.IsType<PathLookup.File>(result[1]).NodeId);
    }

    // Escenario: enlazar con prueba de posesion
    [Fact]
    public async Task A_Blob_is_linkable_only_by_a_user_who_uploaded_a_Version_with_that_hash_including_previous_and_trashed_ones()
    {
        await using var rig = await NewRigAsync();
        await CommitAsync(rig, rig.Tree.Root.Id.Value, "doc.txt", "old content");
        await CommitAsync(rig, rig.Tree.Root.Id.Value, "doc.txt", "new content"); // old becomes a previous Version
        var trashed = FileId(await CommitAsync(rig, rig.Tree.Root.Id.Value, "tr.txt", "in the trash"));
        await TrashUnderAsync(rig, trashed, rig.Tree.Root.Id.Value);

        Task<bool> Linkable(string content, Guid user) => WithIngestionAsync(rig, i => i.IsBlobLinkableAsync(Sha(Bytes(content)), user, CancellationToken.None));

        Assert.True(await Linkable("new content", Lucia));
        Assert.True(await Linkable("old content", Lucia));
        Assert.True(await Linkable("in the trash", Lucia));
        Assert.False(await Linkable("new content", Pedro));
        Assert.False(await Linkable("never uploaded", Lucia));
    }

    [Fact]
    public async Task A_Blob_that_is_not_Present_is_not_linkable_even_for_its_uploader()
    {
        await using var rig = await NewRigAsync();
        await CommitAsync(rig, rig.Tree.Root.Id.Value, "a.txt", "content");
        await rig.Db.ScalarAsync<int>($"WITH u AS (UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{Sha(Bytes("content"))}' RETURNING 1) SELECT count(*)::int FROM u");

        Assert.False(await WithIngestionAsync(rig, i => i.IsBlobLinkableAsync(Sha(Bytes("content")), Lucia, CancellationToken.None)));
    }

    [Fact]
    public async Task The_possession_lookup_has_its_composite_index_on_the_hash_and_the_uploader()
    {
        await using var rig = await NewRigAsync();

        var columns = await rig.Db.ScalarAsync<int>(
            "SELECT count(*)::int FROM pg_indexes WHERE schemaname = 'storage' AND tablename = 'file_versions' " +
            "AND indexdef LIKE '%(\"BlobHash\", \"UploadedByUserId\")%'");

        Assert.Equal(1, columns);
    }

    // Escenario: la papelera acotada pierde la carrera contra un movimiento
    [Fact]
    public async Task A_File_moved_out_of_the_ancestor_while_the_trash_waits_for_the_tree_lock_is_OutsideAncestor_and_stays_active()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var otros = await rig.Tree.AddAsync(rig.Tree.Root, "Otros");
        var a = FileId(await CommitAsync(rig, fotos.Id.Value, "a.jpg", "photo"));
        var moverHoldsTree = Signal();
        var releaseMover = Signal();
        var first = true;
        rig.Db.Hook.OnLock = async (point, _, _) =>
        {
            if (point == StorageLockPoints.Tree && first)
            {
                first = false;
                moverHoldsTree.TrySetResult();
                await releaseMover.Task;
            }
        };
        await using var scope = rig.Db.Scope();
        var file = (await scope.ServiceProvider.GetRequiredService<INodeRepository>().GetAsync(new NodeId(a), CancellationToken.None))!;

        var mover = rig.Tree.MoveAsync(file, otros);
        await Within(moverHoldsTree.Task);
        var trash = TrashUnderAsync(rig, a, fotos.Id.Value);
        await Task.Delay(500); // only to give the trash time to queue; the assertion is on the lock, not on the sleep
        Assert.False(trash.IsCompleted, "the trash must wait for the tree lock");
        releaseMover.SetResult();
        await Within(mover);

        Assert.IsType<TrashFileResult.OutsideAncestor>(await Within(trash));
        Assert.Equal("Active", await StateOfAsync(rig, a));
        Assert.DoesNotContain(rig.Audit, r => r.Action == StorageAuditActions.NodeTrashed);
    }

    // Escenario: la papelera acotada contra una subida de la misma version
    [Fact]
    public async Task Trashing_a_File_while_a_new_Version_of_it_is_committed_ends_in_a_documented_result_and_a_consistent_tree()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var a = FileId(await CommitAsync(rig, fotos.Id.Value, "a.jpg", "v1"));
        var trasherHolds = Signal();
        var releaseTrasher = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && key.Equals(a.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                trasherHolds.TrySetResult();
                await releaseTrasher.Task;
            }
        };

        var trash = TrashUnderAsync(rig, a, fotos.Id.Value);
        await Within(trasherHolds.Task);
        var commit = CommitAsync(rig, fotos.Id.Value, "a.jpg", "v2");
        await Task.Delay(300);
        releaseTrasher.SetResult();

        Assert.IsType<TrashFileResult.Trashed>(await Within(trash));
        var committed = await Within(commit); // no exception: the result is one of the documented ones
        Assert.True(committed is CommitVersionResult.NodeInTrash or CommitVersionResult.Created or CommitVersionResult.Superseded, committed.ToString());
        Assert.Equal(0, await rig.Db.ScalarAsync<int>(
            $"SELECT count(*)::int FROM storage.nodes WHERE \"State\" = 'Active' AND \"Id\" = '{a}'"));
    }

    // Escenario: permiso denegado (con el autorizador real y un DeviceRoot)
    [Fact]
    public async Task A_Device_cannot_trash_a_File_outside_its_DeviceRoot_Denied_with_access_denied_audited()
    {
        await using var rig = await NewRigAsync(realAuthorization: true);
        var deviceRoot = await rig.Tree.AddAsync(rig.Tree.Root, "Movil de Lucia", NodeKind.DeviceRoot);
        var outside = await rig.Tree.AddAsync(rig.Tree.Root, "Outside");
        var device = await rig.Db.ScalarAsync<Guid>($"SELECT \"DeviceId\" FROM storage.nodes WHERE \"Id\" = '{deviceRoot.Id.Value}'");
        var principal = DeviceOf(rig.Tree.Owner.Value, device);
        var inside = FileId(await CommitAsync(rig, deviceRoot.Id.Value, "in.jpg", "inside", rig.Tree.Owner.Value, device));
        var other = FileId(await CommitAsync(rig, outside.Id.Value, "out.jpg", "outside", rig.Tree.Owner.Value, device, rig.Tree.OwnerPrincipal));

        var denied = await TrashUnderAsync(rig, other, outside.Id.Value, principal);
        var allowed = await TrashUnderAsync(rig, inside, deviceRoot.Id.Value, principal);

        Assert.IsType<TrashFileResult.Denied>(denied);
        Assert.IsType<TrashFileResult.Trashed>(allowed);
        Assert.Equal("Active", await StateOfAsync(rig, other));
        Assert.Contains(rig.Audit, r => r.Action == StorageAuditActions.AccessDenied && r.NodeId == other);
    }

    // Escenario: contar los Ficheros activos bajo un Nodo
    [Fact]
    public async Task Active_Files_under_a_Node_are_counted_without_the_trashed_ones_and_an_empty_folder_is_zero()
    {
        await using var rig = await NewRigAsync();
        var fotos = await rig.Tree.AddAsync(rig.Tree.Root, "Fotos");
        var year = await rig.Tree.AddAsync(fotos, "2026");
        var empty = await rig.Tree.AddAsync(rig.Tree.Root, "Vacia");
        foreach (var n in new[] { "a", "b", "c" })
            await CommitAsync(rig, fotos.Id.Value, n + ".jpg", n);
        await CommitAsync(rig, year.Id.Value, "d.jpg", "d");
        await CommitAsync(rig, year.Id.Value, "e.jpg", "e");
        var gone = FileId(await CommitAsync(rig, year.Id.Value, "f.jpg", "f"));
        await TrashUnderAsync(rig, gone, year.Id.Value);

        Assert.Equal(5, await WithIngestionAsync(rig, i => i.CountActiveFilesUnderAsync(fotos.Id.Value, CancellationToken.None)));
        Assert.Equal(0, await WithIngestionAsync(rig, i => i.CountActiveFilesUnderAsync(empty.Id.Value, CancellationToken.None)));
    }
}
