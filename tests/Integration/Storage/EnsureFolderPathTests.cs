using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0052: <c>IStorageIngestion.EnsureFolderPathAsync</c> on PostgreSQL, and the cross with a subtree lock by <c>Id</c> (storage.md 6.14, N2).
/// Authorization and audit are fakes here: what is under test is the path and its locks.
/// </summary>
public sealed class EnsureFolderPathTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private sealed class AllowAll(bool allowed = true) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(allowed ? new AuthorizationDecision.Allowed(false) : new AuthorizationDecision.Denied(DenialReason.NodeNotFound));
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullEvents : IStorageEventPublisher
    {
        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private static readonly CurrentPrincipal Lucia = new(DeviceCloud.Identity.Contracts.PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(),
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private Task<StorageTestDatabase> NewDatabaseAsync(bool allowed = true, int attempts = 3) =>
        fixture.CreateAsync(services =>
        {
            services.AddSingleton<IAuthorizationService>(new AllowAll(allowed));
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IStorageEventPublisher>(new NullEvents());
        }, new TransactionRetrySettings(attempts, TimeSpan.FromMilliseconds(10)));

    private static async Task<FolderResult> EnsureAsync(StorageTestDatabase db, Guid baseNode, string path, CurrentPrincipal? principal = null)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().EnsureFolderPathAsync(principal ?? Lucia, baseNode, path, CancellationToken.None);
    }

    private static Task<T> Within<T>(Task<T> task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static Task Within(Task task, int seconds = 30) => task.WaitAsync(TimeSpan.FromSeconds(seconds));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A Guid that PostgreSQL sorts by the given first byte (uuid order is bytewise, unlike <see cref="Guid.CompareTo"/>).</summary>
    private static NodeId OrderedId(byte first)
    {
        var bytes = new byte[16];
        Random.Shared.NextBytes(bytes);
        bytes[0] = first;
        return new NodeId(new Guid(bytes, bigEndian: true));
    }

    private static async Task<int> CountAsync(StorageTestDatabase db) => await db.ScalarAsync<int>("SELECT count(*)::int FROM storage.nodes");

    // Escenario: ruta de ingesta
    [Fact]
    public async Task A_relative_path_creates_the_three_folders_and_a_second_call_creates_nothing()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();

        var first = Assert.IsType<FolderResult.Ok>(await EnsureAsync(db, tree.Root.Id.Value, "DCIM/Camera/2026"));
        var afterFirst = await CountAsync(db);
        var second = Assert.IsType<FolderResult.Ok>(await EnsureAsync(db, tree.Root.Id.Value, "DCIM/Camera/2026"));

        Assert.Equal(4, afterFirst); // the root and three folders
        Assert.Equal(afterFirst, await CountAsync(db));
        Assert.Equal(first.FolderNodeId, second.FolderNodeId);
        var last = await db.ScalarAsync<string>($"SELECT \"Name\" FROM storage.nodes WHERE \"Id\" = '{first.FolderNodeId}'");
        Assert.Equal("2026", last);
        Assert.Equal(3, await db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.node_closure WHERE \"DescendantId\" = '{first.FolderNodeId}' AND \"Depth\" > 0"));
    }

    [Fact]
    public async Task Segments_that_differ_in_case_reuse_the_existing_folder_and_an_empty_path_returns_the_base()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var fotos = await tree.AddAsync(tree.Root, "Fotos");

        var reused = Assert.IsType<FolderResult.Ok>(await EnsureAsync(db, tree.Root.Id.Value, "FOTOS"));
        var same = Assert.IsType<FolderResult.Ok>(await EnsureAsync(db, fotos.Id.Value, ""));

        Assert.Equal(fotos.Id.Value, reused.FolderNodeId);
        Assert.Equal(fotos.Id.Value, same.FolderNodeId);
        Assert.Equal(2, await CountAsync(db));
    }

    [Fact]
    public async Task A_segment_that_is_a_File_is_a_NameConflict_and_nothing_is_created_below()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        await tree.AddAsync(tree.Root, "nota", NodeKind.File);

        var result = await EnsureAsync(db, tree.Root.Id.Value, "nota/dentro");

        Assert.IsType<FolderResult.NameConflict>(result);
        Assert.Equal(2, await CountAsync(db));
    }

    [Fact]
    public async Task Denied_Invalid_and_missing_base_results_create_nothing()
    {
        await using var denied = await NewDatabaseAsync(allowed: false);
        var deniedTree = await new TreeDriver(denied).CreateSpaceAsync();
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, "f", NodeKind.File);

        Assert.IsType<FolderResult.Denied>(await EnsureAsync(denied, deniedTree.Root.Id.Value, "a/b"));
        Assert.Equal("invalid_name", Assert.IsType<FolderResult.Invalid>(await EnsureAsync(db, tree.Root.Id.Value, "a/../b")).Code);
        Assert.Equal("node_not_found", Assert.IsType<FolderResult.Invalid>(await EnsureAsync(db, Guid.NewGuid(), "a")).Code);
        Assert.Equal("parent_not_folder", Assert.IsType<FolderResult.Invalid>(await EnsureAsync(db, file.Id.Value, "a")).Code);
        Assert.Equal(1, await CountAsync(denied));
        Assert.Equal(2, await CountAsync(db));
    }

    [Fact]
    public async Task Two_simultaneous_calls_for_the_same_path_end_with_the_same_folders()
    {
        await using var db = await NewDatabaseAsync();
        var tree = await new TreeDriver(db).CreateSpaceAsync();

        var results = await Within(Task.WhenAll(Enumerable.Range(0, 4).Select(_ => EnsureAsync(db, tree.Root.Id.Value, "DCIM/Camera/2026"))));

        var ids = results.Select(r => Assert.IsType<FolderResult.Ok>(r).FolderNodeId).Distinct().ToList();
        Assert.Single(ids);
        Assert.Equal(4, await CountAsync(db));
    }

    // Escenario: N2, el cruce con un bloqueo de subárbol por Id
    // The subtree lock sorts by Id: it takes B (the lowest Id) and then A. A path resolved top-down inside ONE transaction holds A (FOR SHARE) and then
    // asks for B: a cycle. This test builds that cycle with the primitives and shows PostgreSQL has to break it.
    [Fact]
    public async Task N2_one_transaction_that_locks_the_path_top_down_crosses_with_a_subtree_lock_by_Id()
    {
        await using var db = await NewDatabaseAsync(attempts: 1);
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A", id: OrderedId(0xF0));
        var b = await tree.AddAsync(a, "B", id: OrderedId(0x01));
        var holdsA = Signal();
        var release = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.ParentForInsert && key.Equals(a.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                holdsA.TrySetResult();
                await release.Task;
            }
        };

        var topDown = Task.Run(async () =>
        {
            await using var scope = db.Scope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockParentForInsertAsync(a.Id, ct);
                await nodes.LockParentForInsertAsync(b.Id, ct);
                return 0;
            }, CancellationToken.None);
        });
        await Within(holdsA.Task);
        var trash = tree.TrashAsync(a);
        await Task.Delay(500); // the trash now holds B and waits for A
        release.SetResult();

        var outcomes = await Within(Task.WhenAll(Attempt(topDown), Attempt(trash)));

        Assert.Single(outcomes, e => e is StorageBusyException); // PostgreSQL broke the cycle: exactly one side was the victim
    }

    // Same cross, with the chosen design (one short transaction per segment): nobody holds A while waiting for B.
    [Fact]
    public async Task N2_EnsureFolderPath_does_not_cross_with_a_subtree_lock_by_Id_and_ends_with_NodeInTrash()
    {
        await using var db = await NewDatabaseAsync(attempts: 1);
        var tree = await new TreeDriver(db).CreateSpaceAsync();
        var a = await tree.AddAsync(tree.Root, "A", id: OrderedId(0xF0));
        await tree.AddAsync(a, "B", id: OrderedId(0x01));
        var trashHoldsLocks = Signal();
        var releaseTrash = Signal();
        db.Hook.OnLock = async (point, key, _) =>
        {
            if (point == StorageLockPoints.Subtree && key.Equals(a.Id.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                trashHoldsLocks.TrySetResult();
                await releaseTrash.Task;
            }
        };

        var trash = tree.TrashAsync(a); // locks A and B (B first), then waits here
        await Within(trashHoldsLocks.Task);
        var ensure = EnsureAsync(db, a.Id.Value, "B/C");
        await Task.Delay(500);
        Assert.False(ensure.IsCompleted, "the segment under B must wait for the subtree lock");
        releaseTrash.SetResult();

        await Within(trash);
        Assert.IsType<FolderResult.NodeInTrash>(await Within(ensure));
        Assert.Equal(3, await CountAsync(db)); // root, A and B: C was never created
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
