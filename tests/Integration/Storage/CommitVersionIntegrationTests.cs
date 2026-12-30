using System.Security.Cryptography;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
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
/// Issue 0055: <c>IStorageIngestion.StoreBlobAsync</c> and <c>CommitVersionAsync</c> on PostgreSQL and the file system Blob store.
/// Authorization is a fake with a deny list (what is under test is the transaction, its locks and its counters).
/// </summary>
public sealed partial class CommitVersionIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class Authorization(HashSet<Guid> denied) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(denied.Contains(nodeId)
                ? new AuthorizationDecision.Denied(DenialReason.NodeNotFound)
                : new AuthorizationDecision.Allowed(false));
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

    private sealed class CapturingEvents(List<IStorageEvent> events) : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
        {
            lock (events)
                events.Add(@event);
            return Task.CompletedTask;
        }
    }

    /// <summary>Runs a callback right after a successful PUT: the harness uses it to force the state the garbage collector would set.</summary>
    private sealed class HookedBlobStore(IBlobStore inner) : IBlobStore
    {
        public Func<BlobHash, Task>? AfterPut { get; set; }

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => inner.ExistsAsync(hash, ct);

        public async Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct)
        {
            await inner.PutAsync(hash, content, size, ct);
            if (AfterPut is { } after)
                await after(hash);
        }

        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) => inner.OpenReadAsync(hash, range, ct);
        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => inner.DeleteAsync(hash, ct);
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required StorageTestDatabase Db { get; init; }
        public required HookedBlobStore Store { get; init; }
        public required string Root { get; init; }
        public required HashSet<Guid> Denied { get; init; }
        public required List<AuditRecord> Audit { get; init; }
        public required List<IStorageEvent> Events { get; init; }
        public required ShiftedClock Clock { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static readonly Guid LuciaUser = Guid.NewGuid();

    private static CurrentPrincipal Device(Guid deviceId, Guid? user = null) => new(DeviceCloud.Identity.Contracts.PrincipalType.Device, deviceId, user ?? LuciaUser,
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static readonly Guid Pc = Guid.NewGuid();
    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly DateTimeOffset T10 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T09 = T10.AddHours(-1);

    /// <summary>Answers nothing about users: the policy only asks for the owner of a Space and for an Admin's reach.</summary>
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

    private async Task<Rig> NewRigAsync(bool realAuthorization = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "commit-version-" + Guid.NewGuid().ToString("N"));
        var store = new HookedBlobStore(new FileSystemBlobStore(root));
        var denied = new HashSet<Guid>();
        var audit = new List<AuditRecord>();
        var events = new List<IStorageEvent>();
        var clock = new ShiftedClock();
        var db = await fixture.CreateAsync(services =>
        {
            QueriesOverService.Register(services);
            if (realAuthorization)
            {
                services.AddSingleton<IIdentityQueries>(new NoIdentity());
                // The scenario only needs the filters (Device reach) and the owner, which the service decides before reading any ACL fact.
                services.AddScoped<IAuthorizationService>(sp => new DeviceCloud.Authorization.Application.AuthorizationService(
                    sp.GetRequiredService<IStorageQueries>(), sp.GetRequiredService<IIdentityQueries>(), null!, null!, null!, null!,
                    new FixedAuthorizationSettings(), new DeviceCloud.Authorization.Application.AuthorizationRequestCache(),
                    sp.GetRequiredService<IAuditLog>(), TimeProvider.System, []));
            }
            else
                services.AddSingleton<IAuthorizationService>(new Authorization(denied));
            services.AddSingleton<IAuditLog>(new CapturingAudit(audit));
            services.AddSingleton<IStorageEventPublisher>(new CapturingEvents(events));
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<TimeProvider>(clock);
        });
        return new Rig { Db = db, Store = store, Root = root, Denied = denied, Audit = audit, Events = events, Clock = clock };
    }

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<BlobStoreResult> StoreAsync(Rig rig, byte[] bytes, string? declaredHash = null)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>()
            .StoreBlobAsync(declaredHash ?? Sha(bytes), new MemoryStream(bytes), bytes.Length, CancellationToken.None);
    }

    private static async Task<CommitVersionResult> CommitAsync(Rig rig, Guid deviceId, Guid parent, string name, byte[] bytes, DateTimeOffset mtime, Guid? user = null)
    {
        await using var scope = rig.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().CommitVersionAsync(Device(deviceId, user),
            new CommitVersionRequest(parent, name, Sha(bytes), bytes.Length, mtime, deviceId), CancellationToken.None);
    }

    private static async Task<CommitVersionResult> StoreAndCommitAsync(Rig rig, Guid deviceId, Guid parent, string name, byte[] bytes, DateTimeOffset mtime)
    {
        await StoreAsync(rig, bytes);
        return await CommitAsync(rig, deviceId, parent, name, bytes, mtime);
    }

    private static Task<int> CountAsync(Rig rig, string sql) => rig.Db.ScalarAsync<int>($"SELECT count(*)::int FROM {sql}");

    private static Task<long> SpaceUsageAsync(Rig rig) =>
        rig.Db.ScalarAsync<long>("SELECT coalesce(sum(\"UsedBytes\"), 0)::bigint FROM storage.usage_counters WHERE \"ScopeType\" = 'Space'");

    private static Task<int> BlobCountAsync(Rig rig, string hash, string state) =>
        CountAsync(rig, $"storage.blobs WHERE \"Hash\" = '{hash}' AND \"State\" = '{state}'");

    private static Task<long> RefCountAsync(Rig rig, string hash) =>
        rig.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{hash}'");

    private static Task<int> VersionsOfAsync(Rig rig, string name) =>
        CountAsync(rig, $"storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = '{name}'");

    private static Task<int> CurrentOfAsync(Rig rig, string name) =>
        CountAsync(rig, $"storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE n.\"Name\" = '{name}' AND v.\"IsCurrent\"");

    private static Task<int> FilesNamedAsync(Rig rig, string name) =>
        CountAsync(rig, $"storage.nodes WHERE \"Name\" = '{name}' AND \"Kind\" = 'File'");

    private static Task<int> ActiveUnderInactiveAsync(Rig rig) =>
        CountAsync(rig, "storage.nodes n JOIN storage.nodes p ON p.\"Id\" = n.\"ParentId\" WHERE n.\"State\" = 'Active' AND p.\"State\" <> 'Active'");

    private static Task SetStateAsync(Rig rig, string hash, string state) =>
        rig.Db.ScalarAsync<int>($"WITH u AS (UPDATE storage.blobs SET \"State\" = '{state}', \"DeletingSince\" = now() WHERE \"Hash\" = '{hash}' RETURNING 1) SELECT count(*)::int FROM u");

    private static Task<int> DisableVersioningAsync(Rig rig, Node node) =>
        rig.Db.ScalarAsync<int>(
            $"WITH i AS (INSERT INTO storage.node_versioning_overrides (\"NodeId\", \"VersioningEnabled\", \"MaxVersions\", \"MaxAgeDays\", \"SetAt\", \"SetByType\", \"SetById\", \"SetByUserId\") " +
            $"VALUES ('{node.Id.Value}', false, NULL, NULL, now(), 'User', '{LuciaUser}', '{LuciaUser}') RETURNING 1) SELECT count(*)::int FROM i");

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static NodeId OrderedId(byte first)
    {
        var bytes = new byte[16];
        Random.Shared.NextBytes(bytes);
        bytes[0] = first;
        return new NodeId(new Guid(bytes, bigEndian: true));
    }

    private static bool Is(string key, Node node) => key.Equals(node.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase);

    // Escenario: primera Versión
    [Fact]
    public async Task First_version_creates_the_File_with_one_current_version_RefCount_one_and_audit()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var dcim = await tree.AddAsync(tree.Root, "DCIM");
        var bytes = Bytes("first");

        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, bytes));
        var created = Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", bytes, T10));

        Assert.True(created.IsCurrent);
        Assert.Equal((1, 1), (await VersionsOfAsync(rig, "a.jpg"), await CurrentOfAsync(rig, "a.jpg")));
        Assert.Equal(1, await RefCountAsync(rig, Sha(bytes)));
        Assert.Equal(1, await BlobCountAsync(rig, Sha(bytes), "Present"));
        Assert.Equal(bytes.Length, await SpaceUsageAsync(rig));
        Assert.Contains(rig.Audit, r => r.Action == StorageAuditActions.VersionCreated && r.TargetId == created.VersionId);
        Assert.Contains(rig.Events, e => e is FileVersionCreated v && v.VersionId == created.VersionId);
    }

    // Escenario: deduplicación
    [Fact]
    public async Task Deduplication_keeps_one_object_and_usage_is_the_sum_of_both_Versions()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var bytes = Bytes("same content");

        await StoreAndCommitAsync(rig, Phone, tree.Root.Id.Value, "a.jpg", bytes, T10);
        Assert.Equal(BlobStoreResult.AlreadyPresent, await StoreAsync(rig, bytes));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, Phone, tree.Root.Id.Value, "b.jpg", bytes, T10));

        Assert.Equal(2, await RefCountAsync(rig, Sha(bytes)));
        Assert.Single(await rig.Store.ListAsync(CancellationToken.None).ToListAsync());
        Assert.Equal(2L * bytes.Length, await SpaceUsageAsync(rig));
    }

    // Escenario: dos Dispositivos con versiones distintas
    [Fact]
    public async Task An_older_Version_from_another_Device_is_kept_and_the_current_stays_the_newer_one()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var pc = Bytes("from the pc");
        var phone = Bytes("from the phone");

        await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", pc, T10);
        var older = Assert.IsType<CommitVersionResult.Created>(await StoreAndCommitAsync(rig, Phone, tree.Root.Id.Value, "doc.txt", phone, T09));

        Assert.False(older.IsCurrent);
        Assert.Equal((2, 1), (await VersionsOfAsync(rig, "doc.txt"), await CurrentOfAsync(rig, "doc.txt")));
        Assert.Equal(1, await CountAsync(rig, $"storage.file_versions WHERE \"BlobHash\" = '{Sha(pc)}' AND \"IsCurrent\""));
        Assert.Equal((long)pc.Length + phone.Length, await SpaceUsageAsync(rig));
    }

    // Escenario: sin cambios
    [Fact]
    public async Task The_same_Blob_as_the_current_Version_is_Unchanged_and_creates_nothing()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var bytes = Bytes("doc");
        await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", bytes, T10);

        Assert.IsType<CommitVersionResult.Unchanged>(await CommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", bytes, T10.AddMinutes(5)));

        Assert.Equal(1, await VersionsOfAsync(rig, "doc.txt"));
        Assert.Equal(1, await RefCountAsync(rig, Sha(bytes)));
        Assert.Equal(bytes.Length, await SpaceUsageAsync(rig));
    }

    // Escenario: versionado desactivado
    [Fact]
    public async Task With_versioning_off_the_new_Version_replaces_the_old_one_and_usage_drops_its_size()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await DisableVersioningAsync(rig, tree.Root);
        var h1 = Bytes("version one, longer");
        var h2 = Bytes("two");
        await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", h1, T09);

        Assert.IsType<CommitVersionResult.Created>(await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", h2, T10));

        Assert.Equal((1, 1), (await VersionsOfAsync(rig, "doc.txt"), await CurrentOfAsync(rig, "doc.txt")));
        Assert.Equal(0, await RefCountAsync(rig, Sha(h1)));
        Assert.Equal(1, await RefCountAsync(rig, Sha(h2)));
        Assert.Equal(h2.Length, await SpaceUsageAsync(rig));
        Assert.Contains(rig.Events, e => e is FileVersionPurged { Reason: FilePurgeReason.Replaced });
    }

    // Escenario: Blob que el GC está borrando
    [Fact]
    public async Task A_Blob_being_deleted_is_BlobUnavailable_and_nothing_is_created()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var bytes = Bytes("going away");
        await StoreAsync(rig, bytes);
        await SetStateAsync(rig, Sha(bytes), "Deleting");

        Assert.IsType<CommitVersionResult.BlobUnavailable>(await CommitAsync(rig, Pc, tree.Root.Id.Value, "a.txt", bytes, T10));

        Assert.Equal(0, await FilesNamedAsync(rig, "a.txt"));
        Assert.Equal(0, await CountAsync(rig, "storage.file_versions"));
        Assert.Equal(0, await RefCountAsync(rig, Sha(bytes)));
        Assert.Equal(0, await SpaceUsageAsync(rig));
    }

    // Escenario: hash que no coincide
    [Fact]
    public async Task Content_that_is_not_the_declared_SHA256_fails_with_hash_mismatch_and_no_Blob_is_registered_as_present()
    {
        await using var rig = await NewRigAsync();
        var declared = Sha(Bytes("what the device said"));

        var result = await StoreAsync(rig, Bytes("what it really sent"), declared);

        Assert.Equal(BlobStoreResult.HashMismatch, result);
        Assert.Equal(0, await BlobCountAsync(rig, declared, "Present"));
        Assert.False(await rig.Store.ExistsAsync(new BlobHash(declared), CancellationToken.None));
    }

    // Escenario: nombre ocupado por una carpeta
    [Fact]
    public async Task A_folder_with_the_name_is_NameConflict()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await tree.AddAsync(tree.Root, "a.jpg");
        var bytes = Bytes("x");

        Assert.IsType<CommitVersionResult.NameConflict>(await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "a.jpg", bytes, T10));

        Assert.Equal(0, await FilesNamedAsync(rig, "a.jpg"));
    }

    // Escenario: dos commits crean a la vez el mismo File nuevo
    [Fact]
    public async Task Two_commits_that_create_the_same_new_File_at_once_end_with_one_File_two_Versions_and_one_current()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var docs = await tree.AddAsync(tree.Root, "Docs");
        var a = Bytes("from the pc");
        var b = Bytes("from the phone");
        await StoreAsync(rig, a);
        await StoreAsync(rig, b);
        // Both look the File up (and miss it) before either creates it.
        var arrivals = 0;
        var both = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.OrderedNode && Is(key, docs))
            {
                if (Interlocked.Increment(ref arrivals) == 2)
                    both.TrySetResult();
                await both.Task;
            }
        };

        var results = await Within(Task.WhenAll(
            CommitAsync(rig, Pc, docs.Id.Value, "nota.txt", a, T10),
            CommitAsync(rig, Phone, docs.Id.Value, "nota.txt", b, T09)));

        Assert.All(results, r => Assert.IsType<CommitVersionResult.Created>(r));
        Assert.Equal(1, await FilesNamedAsync(rig, "nota.txt"));
        Assert.Equal((2, 1), (await VersionsOfAsync(rig, "nota.txt"), await CurrentOfAsync(rig, "nota.txt")));
        Assert.Equal((long)a.Length + b.Length, await SpaceUsageAsync(rig));
    }

    // Escenario: reintento tras perder la respuesta
    [Fact]
    public async Task Confirming_again_a_non_current_Version_is_Unchanged_and_usage_does_not_change()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var current = Bytes("current");
        var old = Bytes("old one");
        await StoreAndCommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", current, T10);
        await StoreAndCommitAsync(rig, Phone, tree.Root.Id.Value, "doc.txt", old, T09);
        var usage = await SpaceUsageAsync(rig);

        Assert.IsType<CommitVersionResult.Unchanged>(await CommitAsync(rig, Phone, tree.Root.Id.Value, "doc.txt", old, T09));

        Assert.Equal(2, await VersionsOfAsync(rig, "doc.txt"));
        Assert.Equal(usage, await SpaceUsageAsync(rig));
        Assert.Equal(1, await RefCountAsync(rig, Sha(old)));
    }

    // Escenario: alta bajo una carpeta que se envía a la papelera a la vez
    [Fact]
    public async Task A_commit_that_holds_the_parent_when_DCIM_is_trashed_ends_in_the_trash_with_it()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var dcim = await tree.AddAsync(tree.Root, "DCIM");
        var bytes = Bytes("photo");
        await StoreAsync(rig, bytes);
        var holdsParent = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.OrderedNode && Is(key, dcim))
            {
                holdsParent.TrySetResult();
                await release.Task;
            }
        };

        var commit = CommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", bytes, T10);
        await Within(holdsParent.Task);
        var trash = tree.TrashWithUseCaseAsync(dcim); // waits for the share lock on DCIM held by the commit
        await Task.Delay(500);
        release.SetResult();

        await Within(Task.WhenAll(commit, trash));
        Assert.IsType<CommitVersionResult.Created>(await commit);
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
        Assert.Equal(1, await CountAsync(rig, "storage.nodes WHERE \"Name\" = 'a.jpg' AND \"State\" <> 'Active'"));
    }

    [Fact]
    public async Task A_commit_that_arrives_when_DCIM_is_already_locked_for_trash_is_NodeInTrash_and_creates_nothing()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var dcim = await tree.AddAsync(tree.Root, "DCIM");
        var bytes = Bytes("photo");
        await StoreAsync(rig, bytes);
        var trashHolds = Signal();
        var releaseTrash = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && Is(key, dcim))
            {
                trashHolds.TrySetResult();
                await releaseTrash.Task;
            }
        };

        var trash = tree.TrashWithUseCaseAsync(dcim);
        await Within(trashHolds.Task);
        var commit = CommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", bytes, T10);
        await Task.Delay(500);
        Assert.False(commit.IsCompleted, "the commit must wait for the lock on the parent");
        releaseTrash.SetResult();

        await Within(trash);
        Assert.IsType<CommitVersionResult.NodeInTrash>(await Within(commit));
        Assert.Equal(0, await FilesNamedAsync(rig, "a.jpg"));
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
    }

    // Escenario: el GC empieza a borrar el Blob durante la subida
    [Fact]
    public async Task When_the_row_becomes_Deleting_during_the_PUT_StoreBlob_is_Unavailable_and_no_row_is_Present()
    {
        await using var rig = await NewRigAsync();
        var bytes = Bytes("being uploaded");
        rig.Store.AfterPut = hash => SetStateAsync(rig, hash.Value, "Deleting");

        var result = await StoreAsync(rig, bytes);

        Assert.Equal(BlobStoreResult.Unavailable, result);
        Assert.Equal(0, await BlobCountAsync(rig, Sha(bytes), "Present"));
    }

    // Escenario: permiso denegado (con el autorizador real y un DeviceRoot)
    [Fact]
    public async Task A_linked_Device_is_Denied_outside_its_DeviceRoot_with_access_denied_audited_and_allowed_inside()
    {
        await using var rig = await NewRigAsync(realAuthorization: true);
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var deviceRoot = await tree.AddAsync(tree.Root, "Movil de Lucia", NodeKind.DeviceRoot);
        var outside = await tree.AddAsync(tree.Root, "Outside");
        var device = await rig.Db.ScalarAsync<Guid>($"SELECT \"DeviceId\" FROM storage.nodes WHERE \"Id\" = '{deviceRoot.Id.Value}'");
        var bytes = Bytes("only inside");
        await StoreAsync(rig, bytes);

        var denied = await CommitAsync(rig, device, outside.Id.Value, "a.jpg", bytes, T10, tree.Owner.Value);
        var allowed = await CommitAsync(rig, device, deviceRoot.Id.Value, "a.jpg", bytes, T10, tree.Owner.Value);

        Assert.IsType<CommitVersionResult.Denied>(denied);
        Assert.IsType<CommitVersionResult.Created>(allowed);
        Assert.Equal(1, await FilesNamedAsync(rig, "a.jpg"));
        Assert.Contains(rig.Audit, r => r.Action == StorageAuditActions.AccessDenied && r.NodeId == outside.Id.Value);
    }

    // Revisión de 0055: contenido vacío con un hash ajeno
    [Fact]
    public async Task Empty_content_with_a_foreign_hash_is_HashMismatch_and_nothing_is_registered()
    {
        await using var rig = await NewRigAsync();
        var foreign = Sha(Bytes("not empty"));

        var result = await StoreAsync(rig, [], foreign);

        Assert.Equal(BlobStoreResult.HashMismatch, result);
        Assert.Equal(0, await CountAsync(rig, $"storage.blobs WHERE \"Hash\" = '{foreign}'"));
        Assert.False(await rig.Store.ExistsAsync(new BlobHash(foreign), CancellationToken.None));
        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, [])); // the real empty content is fine
    }

    // Revisión de 0055: una reserva abandonada por HashMismatch no deja su tamaño
    [Fact]
    public async Task A_reservation_left_by_a_HashMismatch_does_not_leave_its_size_to_the_honest_upload()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var real = Bytes("the real content, longer than five");

        Assert.Equal(BlobStoreResult.HashMismatch, await StoreAsync(rig, Bytes("junk!"), Sha(real)));
        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, real));

        Assert.Equal(real.Length, await rig.Db.ScalarAsync<long>($"SELECT \"Size\" FROM storage.blobs WHERE \"Hash\" = '{Sha(real)}'"));
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, Pc, tree.Root.Id.Value, "a.txt", real, T10));
    }

    [Fact]
    public async Task A_wrong_size_written_between_the_reservation_and_the_confirmation_is_replaced_by_the_verified_size()
    {
        await using var rig = await NewRigAsync();
        var real = Bytes("the real content, longer than five");
        rig.Store.AfterPut = hash => rig.Db.ScalarAsync<int>(
            $"WITH u AS (UPDATE storage.blobs SET \"Size\" = 5 WHERE \"Hash\" = '{hash.Value}' RETURNING 1) SELECT count(*)::int FROM u");

        Assert.Equal(BlobStoreResult.Stored, await StoreAsync(rig, real));

        Assert.Equal(real.Length, await rig.Db.ScalarAsync<long>($"SELECT \"Size\" FROM storage.blobs WHERE \"Hash\" = '{Sha(real)}'"));
    }

    // Revisión de 0055: contadores de usuario con dos autores
    private static Task<long> UserUsageAsync(Rig rig, Guid user) =>
        rig.Db.ScalarAsync<long>($"SELECT coalesce((SELECT \"UsedBytes\" FROM storage.usage_counters WHERE \"ScopeType\" = 'User' AND \"ScopeId\" = '{user}'), 0)::bigint");

    [Fact]
    public async Task With_versioning_on_each_author_is_charged_for_their_own_Version()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var (ana, ben) = (Guid.NewGuid(), Guid.NewGuid());
        var a = Bytes("ana's version");
        var b = Bytes("ben's longer version");
        await StoreAsync(rig, a);
        await StoreAsync(rig, b);

        await CommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", a, T09, ana);
        await CommitAsync(rig, Phone, tree.Root.Id.Value, "doc.txt", b, T10, ben);

        Assert.Equal((long)a.Length, await UserUsageAsync(rig, ana));
        Assert.Equal((long)b.Length, await UserUsageAsync(rig, ben));
        Assert.Equal((long)a.Length + b.Length, await SpaceUsageAsync(rig));
    }

    [Fact]
    public async Task With_versioning_off_the_replaced_Version_is_credited_to_its_author_and_the_new_one_charged_to_its_own()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await DisableVersioningAsync(rig, tree.Root);
        var (ana, ben) = (Guid.NewGuid(), Guid.NewGuid());
        var a = Bytes("ana's version, long enough");
        var b = Bytes("ben's");
        await StoreAsync(rig, a);
        await StoreAsync(rig, b);
        await CommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", a, T09, ana);

        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(rig, Phone, tree.Root.Id.Value, "doc.txt", b, T10, ben));

        Assert.Equal(0, await UserUsageAsync(rig, ana));
        Assert.Equal((long)b.Length, await UserUsageAsync(rig, ben));
        Assert.Equal((long)b.Length, await SpaceUsageAsync(rig));
    }

    [Fact]
    public async Task With_versioning_off_and_the_same_author_the_user_counter_moves_by_the_net_delta()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        await DisableVersioningAsync(rig, tree.Root);
        var ana = Guid.NewGuid();
        var a = Bytes("ana's version, long enough");
        var b = Bytes("ana again");
        await StoreAsync(rig, a);
        await StoreAsync(rig, b);
        await CommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", a, T09, ana);

        await CommitAsync(rig, Pc, tree.Root.Id.Value, "doc.txt", b, T10, ana);

        Assert.Equal((long)b.Length, await UserUsageAsync(rig, ana));
        Assert.Equal((long)b.Length, await SpaceUsageAsync(rig));
    }

    // Escenario: alta de Versión contra papelera con Id(File) menor que Id(padre)
    [Fact]
    public async Task A_new_Version_of_a_File_with_a_lower_Id_than_its_parent_never_ends_in_a_500_when_the_parent_is_trashed()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "a.jpg", NodeKind.File, OrderedId(0x01));
        var dcim = await tree.AddAsync(tree.Root, "DCIM", id: OrderedId(0xF0));
        await tree.MoveAsync(file, dcim);
        var first = Bytes("first");
        var second = Bytes("second");
        await StoreAndCommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", first, T09);
        await StoreAsync(rig, second);
        var trashHolds = Signal();
        var releaseTrash = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && Is(key, dcim))
            {
                trashHolds.TrySetResult();
                await releaseTrash.Task;
            }
        };

        var trash = tree.TrashWithUseCaseAsync(dcim);
        await Within(trashHolds.Task);
        var commit = CommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", second, T10);
        await Task.Delay(500);
        releaseTrash.SetResult();

        await Within(trash);
        var result = await Within(commit);
        Assert.True(result is CommitVersionResult.NodeInTrash or CommitVersionResult.Created, result.ToString());
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
        Assert.Equal(1, await CountAsync(rig, "storage.nodes WHERE \"Name\" = 'a.jpg' AND \"State\" <> 'Active'"));
    }

    // Revisión de 0055: la intercalación inversa del escenario Id(File) < Id(padre)
    [Fact]
    public async Task A_commit_paused_on_the_parent_of_a_File_with_a_lower_Id_creates_the_Version_and_it_ends_in_the_trash_with_the_File()
    {
        await using var rig = await NewRigAsync();
        var tree = await new TreeDriver(rig.Db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "a.jpg", NodeKind.File, OrderedId(0x01));
        var dcim = await tree.AddAsync(tree.Root, "DCIM", id: OrderedId(0xF0));
        await tree.MoveAsync(file, dcim);
        var first = Bytes("first");
        var second = Bytes("second");
        await StoreAndCommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", first, T09);
        await StoreAsync(rig, second);
        var holdsBoth = Signal();
        var release = Signal();
        rig.Db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.OrderedNode && Is(key, dcim))
            {
                holdsBoth.TrySetResult();
                await release.Task;
            }
        };

        var commit = CommitAsync(rig, Phone, dcim.Id.Value, "a.jpg", second, T10);
        await Within(holdsBoth.Task);
        var trash = tree.TrashWithUseCaseAsync(dcim);
        await Task.Delay(500);
        release.SetResult();

        await Within(Task.WhenAll(commit, trash));
        Assert.IsType<CommitVersionResult.Created>(await commit);
        Assert.Equal(2, await VersionsOfAsync(rig, "a.jpg"));
        Assert.Equal(0, await ActiveUnderInactiveAsync(rig));
        Assert.Equal(1, await CountAsync(rig, "storage.nodes WHERE \"Name\" = 'a.jpg' AND \"State\" <> 'Active'"));
    }
}
