using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Storage.CrossSpaceMoveEndpointsTests;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0173: the interleavings of a move between Spaces (storage.md 12.1, 12.10, 12.11) against the real Host, forced with pause hooks and
/// lock waits. Interleaving 9 (owner changes after authorizing) is in <see cref="CrossSpaceMoveEndpointsTests"/>.
/// </summary>
public sealed class CrossSpaceMoveInterleavingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const int FileSize = 1000;

    /// <summary>
    /// Every case ends here: no counter drift, NodeClosure coherent with ParentId, every subtree in the Space of its root (a child in the Space of its
    /// parent, at any depth) and no active Node under a parent that is not active.
    /// </summary>
    internal static async Task AssertConsistentAsync(OidcTestHost host)
    {
        await AssertTreeAsync(host);
        Assert.Equal(0, await SqlAsync<int>(host, $"""
            SELECT count(*)::int AS "Value" FROM storage.nodes n JOIN storage.nodes p ON p."Id" = n."ParentId"
            WHERE n."State" = 'Active' AND p."State" <> 'Active'
            """));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var recomputed = await scope.ServiceProvider.GetRequiredService<StorageQuotas>().RecomputeUsageAsync(CancellationToken.None);
        Assert.Equal((0, 0), (recomputed.Corrected, recomputed.Failed));
    }

    /// <summary>Stops one caller at a lock point, once. Both hooks are test seams that do nothing in production.</summary>
    private sealed class Pause : IStorageLockHook, IAclMutationHook
    {
        private (string Point, string? Key, Func<Task> Then)? armed;

        public ConcurrentQueue<(string Point, string Key)> Reached { get; } = new();

        public void At(string point, Func<Task> then, string? key = null)
        {
            Reached.Clear();
            armed = (point, key, then);
        }

        public Task AfterLockAsync(string point, string key, CancellationToken ct) => HitAsync(point, key);

        public Task ReachedAsync(AclMutationPoint point, Guid nodeId, CancellationToken ct) => HitAsync(point.ToString(), nodeId.ToString("D"));

        private async Task HitAsync(string point, string key)
        {
            Reached.Enqueue((point, key));
            if (armed is { } a && a.Point == point && (a.Key is null || a.Key == key))
            {
                armed = null;
                await a.Then();
            }
        }

        public void Register(IServiceCollection services)
        {
            services.AddSingleton<IStorageLockHook>(this);
            services.AddSingleton<IAclMutationHook>(this);
        }
    }

    private static Task<int> WaitingAsync(OidcTestHost host) => SqlAsync<int>(host, $"""
        SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()
        """);

    /// <summary>
    /// Runs <paramref name="first"/> until it reaches the point, then <paramref name="second"/> until it either ends or waits for a lock, then lets the
    /// first go on. Returns both results and whether the second had to wait.
    /// </summary>
    private static async Task<(TFirst First, TSecond Second, bool Waited)> RaceAsync<TFirst, TSecond>(
        OidcTestHost host, Pause pause, string point, Func<Task<TFirst>> first, Func<Task<TSecond>> second, string? key = null,
        Action? whilePaused = null)
    {
        Task<TSecond>? other = null;
        var waited = false;
        pause.At(point, async () =>
        {
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(second);
            var clock = Stopwatch.StartNew();
            while (!other.IsCompleted && !(waited = await WaitingAsync(host) > 0))
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "the second caller neither ended nor waited for a lock");
            whilePaused?.Invoke(); // the first caller is still stopped: what it sees cannot move under it
        }, key);
        var a = await first();
        Assert.True(other is not null, $"the first caller never reached {point}: {string.Join(' ', pause.Reached.Select(r => r.Point))}");
        return (a, await other!, waited);
    }

    /// <summary>"Lucía/Album/Viajes/2024/a.jpg", "Lucía/Album/Viajes/b.jpg" and "Fotos familia/Destino", both Spaces of lucia.</summary>
    private sealed record Tree(World W, Space Lucia, Space Fotos, Guid Album, Guid Viajes, Guid Year, Guid Photo, Guid Destino)
    {
        public OidcTestHost Host => W.Host;

        public Task<HttpResponseMessage> Move() => MoveAsync(W, Viajes, Destino);

        public Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? bearer = null) =>
            SendAsync(Host, method, path, body, bearer ?? W.Lucia);

        public async Task AssertUsageAsync(long lucia, long fotos)
        {
            Assert.Equal(lucia, await UsedAsync(W, Lucia));
            Assert.Equal(fotos, await UsedAsync(W, Fotos));
        }
    }

    private static async Task<Tree> TreeAsync(OidcTestHost host)
    {
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var fotos = await SpaceAsync(w, "Fotos familia", w.LuciaId);
        var album = await FolderAsync(w, lucia.Root, "Album");
        var viajes = await FolderAsync(w, album, "Viajes");
        var year = await FolderAsync(w, viajes, "2024");
        var photo = await FileAsync(w, w.LuciaId, year, "a.jpg", FileSize, 1);
        await FileAsync(w, w.LuciaId, viajes, "b.jpg", FileSize, 2);
        return new Tree(w, lucia, fotos, album, viajes, year, photo, await FolderAsync(w, fotos.Root, "Destino"));
    }

    private static async Task<string> Outcome(HttpResponseMessage response) => response.IsSuccessStatusCode
        ? "ok"
        : $"{(int)response.StatusCode} {(await JsonAsync(response)).GetProperty("code").GetString()}";

    // ---- 1, 2 and 3: the move against the trash, a restore and a purge of the same tree ----

    [Theory]
    [InlineData("trash-moved", true, "ok", "409 node_in_trash")]
    [InlineData("trash-moved", false, "ok", "ok")]
    [InlineData("trash-ancestor", true, "ok", "409 node_in_trash")]
    [InlineData("trash-ancestor", false, "ok", "ok")]
    [InlineData("trash-destination", true, "ok", "409 node_in_trash")]
    [InlineData("trash-destination", false, "ok", "ok")]
    [InlineData("restore", true, "ok", "ok")]
    [InlineData("restore", false, "ok", "ok")]
    [InlineData("purge", true, "ok", "ok")]
    [InlineData("purge", false, "ok", "ok")]
    public async Task A_move_and_another_tree_operation_are_serialized(string operation, bool operationFirst, string expected, string expectedSecond)
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        if (operation is "restore" or "purge")
            await OkAsync(t.Send(HttpMethod.Delete, $"/api/nodes/{t.Year}"));
        Func<Task<HttpResponseMessage>> other = operation switch
        {
            "trash-moved" => () => t.Send(HttpMethod.Delete, $"/api/nodes/{t.Viajes}"),
            "trash-ancestor" => () => t.Send(HttpMethod.Delete, $"/api/nodes/{t.Album}"),
            "trash-destination" => () => t.Send(HttpMethod.Delete, $"/api/nodes/{t.Destino}"),
            "restore" => () => t.Send(HttpMethod.Post, $"/api/trash/{t.Year}/restore"),
            _ => () => t.Send(HttpMethod.Delete, $"/api/trash/{t.Year}", new { confirm = true }),
        };

        // The move pauses with every tree lock and the subtree rows; the other operation with its tree lock.
        var (first, second, waited) = operationFirst
            ? await RaceAsync(host, pause, StorageLockPoints.Tree, other, t.Move)
            : await RaceAsync(host, pause, StorageLockPoints.Subtree, t.Move, other);

        Assert.True(waited);
        Assert.Equal((expected, expectedSecond), (await Outcome(first), await Outcome(second)));
        await AssertConsistentAsync(host);
    }

    // ---- 10 (and 1, 2, 3 with a stale SpaceId): what read the SpaceId before the move locks the new tree ----

    [Theory]
    [InlineData("trash")]
    [InlineData("restore")]
    [InlineData("purge")]
    [InlineData("rename")]
    public async Task An_operation_that_read_the_Space_before_the_move_revalidates_it_and_locks_the_new_tree(string operation)
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        if (operation is "restore" or "purge")
            await OkAsync(t.Send(HttpMethod.Delete, $"/api/nodes/{t.Year}"));
        Func<Task<HttpResponseMessage>> stale = operation switch
        {
            "trash" => () => t.Send(HttpMethod.Delete, $"/api/nodes/{t.Year}"),
            "restore" => () => t.Send(HttpMethod.Post, $"/api/trash/{t.Year}/restore"),
            "purge" => () => t.Send(HttpMethod.Delete, $"/api/trash/{t.Year}", new { confirm = true }),
            _ => () => t.Send(HttpMethod.Patch, $"/api/nodes/{t.Year}", new { name = "2025" }),
        };

        var (first, move, waited) = await RaceAsync(host, pause, StorageLockPoints.BeforeTree, stale, t.Move);

        Assert.False(waited); // nothing was locked yet: the move ran to its end in between
        Assert.Equal(("ok", "ok"), (await Outcome(first), await Outcome(move)));
        var locked = pause.Reached.Where(r => r.Point == StorageLockPoints.Tree).Select(r => Guid.Parse(r.Key)).ToList();
        Assert.Equal(t.Fotos.Id, locked[^1]); // revalidated: the last tree lock taken is the one of the Space the Node is in now
        Assert.Equal(2, locked.Count(id => id == t.Lucia.Id)); // the move's and the stale one that was rolled back to the savepoint
        await AssertConsistentAsync(host);
    }

    // ---- 4: a new Version inside the subtree is charged to the Space the File is in when it is committed ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_Version_is_charged_to_the_Space_the_File_is_in_when_it_is_committed(bool commitLocatesFirst)
    {
        const int size = 10_000_000;
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        Task<CommitVersionResult> Commit() => CommitAsync(host, t.W.LuciaId, t.Viajes, "b.jpg", size, 3);

        CommitVersionResult result;
        HttpResponseMessage move;
        if (commitLocatesFirst) // located "Viajes/b.jpg", nothing locked yet
            (result, move, _) = await RaceAsync(host, pause, StorageLockPoints.BeforeOrderedNodes, Commit, t.Move);
        else
        {
            (move, result, var waited) = await RaceAsync(host, pause, StorageLockPoints.Subtree, t.Move, Commit);
            Assert.True(waited);
        }

        await OkAsync(Task.FromResult(move));
        Assert.IsType<CommitVersionResult.Created>(result);
        await t.AssertUsageAsync(0, size + 2 * FileSize);
        await AssertConsistentAsync(host);
    }

    // ---- 5: a backup quota reservation in the destination ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_move_and_a_reservation_in_the_destination_never_exceed_the_quota(bool moveFirst)
    {
        const long quota = 2 * FileSize + 500;
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        await QuotaAsync(t.W, t.Fotos, quota);
        async Task<QuotaReservationResult> Reserve()
        {
            await using var scope = host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", Guid.NewGuid(), t.Fotos.Id, t.W.LuciaId, 1000, DateTimeOffset.UtcNow.AddHours(1)), default);
        }

        var destination = $"Space:{t.Fotos.Id:D}";
        if (moveFirst)
        {
            var (move, reservation, waited) = await RaceAsync(host, pause, StorageLockPoints.Counter, t.Move, Reserve, destination);
            Assert.True(waited);
            await OkAsync(Task.FromResult(move));
            Assert.IsType<QuotaReservationResult.Insufficient>(reservation);
        }
        else
        {
            var (reservation, move, waited) = await RaceAsync(host, pause, StorageLockPoints.Counter, Reserve, t.Move, destination);
            Assert.True(waited);
            Assert.IsType<QuotaReservationResult.Reserved>(reservation);
            await ProblemAsync(move, HttpStatusCode.InsufficientStorage, "quota_exceeded");
            await t.AssertUsageAsync(2 * FileSize, 0);
        }

        Assert.True(await SqlAsync<long>(host, $"""
            SELECT ("UsedBytes" + "ReservedBytes") AS "Value" FROM storage.usage_counters WHERE "ScopeType" = 'Space' AND "ScopeId" = {t.Fotos.Id}
            """) <= quota);
        await AssertConsistentAsync(host);
    }

    // ---- 6: the deletion of the origin or the destination Space ----

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task The_move_and_the_deletion_of_a_Space_are_serialized(bool destination, bool moveHoldsItsLocks)
    {
        var pause = new Pause();
        var after = new AfterAuthorize();
        await using var host = await StartAsync(fixture, services =>
        {
            pause.Register(services);
            after.Register(services);
        });
        var t = await TreeAsync(host);
        var (space, name) = destination ? (t.Fotos, "Fotos familia") : (t.Lucia, "Lucía");
        Task<HttpResponseMessage> Delete() => t.Send(HttpMethod.Delete, $"/api/spaces/{space.Id}", new { confirmName = name }, t.W.Root);

        if (moveHoldsItsLocks)
        {
            var (move, deletion, waited) = await RaceAsync(host, pause, StorageLockPoints.Subtree, t.Move, Delete);
            Assert.True(waited);
            await OkAsync(Task.FromResult(move));
            await OkAsync(Task.FromResult(deletion));
            Assert.Equal(t.Fotos.Id, await SpaceOfAsync(host, t.Viajes));
        }
        else
        {
            // Scenario (c): authorized, then the Space is deleted before any lock.
            after.Run("write", t.Destino, () => OkAsync(Delete()));
            await ProblemAsync(await t.Move(), HttpStatusCode.Conflict, "space_deleting");
            Assert.Equal(t.Lucia.Id, await SpaceOfAsync(host, t.Viajes));
            Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "storage.node.moved");
        }
        await AssertConsistentAsync(host);
    }

    // ---- 7: two crossed moves ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Crossed_moves_take_the_tree_locks_in_one_order_and_both_end(bool toFotosFirst)
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        var y = await FolderAsync(t.W, t.Fotos.Root, "Y");
        Task<HttpResponseMessage> ToFotos() => t.Move();
        Task<HttpResponseMessage> ToLucia() => MoveAsync(t.W, y, t.Lucia.Root);
        var treeLocksWhilePaused = -1;

        var (first, second, waited) = await RaceAsync(host, pause, StorageLockPoints.Tree,
            toFotosFirst ? (Func<Task<HttpResponseMessage>>)ToFotos : ToLucia,
            toFotosFirst ? (Func<Task<HttpResponseMessage>>)ToLucia : ToFotos,
            whilePaused: () => treeLocksWhilePaused = pause.Reached.Count(r => r.Point == StorageLockPoints.Tree));

        Assert.True(waited);
        Assert.Equal(1, treeLocksWhilePaused); // the second waits for the first lock of the order: it holds none the first still needs
        Assert.Equal(("ok", "ok"), (await Outcome(first), await Outcome(second)));
        Assert.Equal((t.Fotos.Id, t.Lucia.Id), (await SpaceOfAsync(host, t.Viajes), await SpaceOfAsync(host, y)));
        await t.AssertUsageAsync(0, 2 * FileSize);
        await AssertConsistentAsync(host);
    }

    [Fact]
    public async Task Crossed_moves_into_each_other_never_make_a_cycle()
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        var y = await FolderAsync(t.W, t.Fotos.Root, "Y");

        var (first, second, waited) = await RaceAsync(host, pause, StorageLockPoints.Subtree,
            () => MoveAsync(t.W, t.Viajes, y), () => MoveAsync(t.W, y, t.Year));

        Assert.True(waited);
        Assert.Equal(("ok", "400 invalid_move"), (await Outcome(first), await Outcome(second)));
        await AssertConsistentAsync(host);
    }

    // ---- 8 and the accepted window of authorization.md 5.5: ACL changes ----

    private static Task<HttpResponseMessage> SetAceAsync(Tree t, Guid node, Guid user, params string[] allow) =>
        t.Send(HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}", new { allow, deny = Array.Empty<string>() });

    [Fact]
    public async Task SetAce_in_the_subtree_that_read_the_path_before_the_move_repeats_with_the_new_one()
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);

        var (ace, move, _) = await RaceAsync(host, pause, nameof(AclMutationPoint.BeforeCommit), () => SetAceAsync(t, t.Year, t.W.PabloId, "read"), t.Move);

        await OkAsync(Task.FromResult(ace));
        await OkAsync(Task.FromResult(move));
        Assert.Equal(2, pause.Reached.Count(r => r.Point == nameof(AclMutationPoint.BeforeCommit) && Guid.Parse(r.Key) == t.Year));
        await AssertConsistentAsync(host);
    }

    private static async Task<(string Pablo, Guid PabloRoot)> PabloAsync(Tree t)
    {
        var space = await SpaceAsync(t.W, "Pablo", t.W.PabloId);
        return (await LoginAsync(t.Host, "pablo"), space.Root);
    }

    // Scenario (f): the ACE that authorized the move is gone when the move locks.
    [Fact]
    public async Task An_ACE_removed_after_authorizing_leaves_the_accepted_window_and_then_nothing_is_visible()
    {
        var after = new AfterAuthorize();
        await using var host = await StartAsync(fixture, after.Register);
        var t = await TreeAsync(host);
        var (pablo, _) = await PabloAsync(t);
        await OkAsync(SetAceAsync(t, t.Viajes, t.W.PabloId, "read", "move", "delete"));
        await OkAsync(SetAceAsync(t, t.Destino, t.W.PabloId, "write"));
        after.Run("write", t.Destino, () => OkAsync(t.Send(HttpMethod.Delete, $"/api/nodes/{t.Viajes}/acl/entries/user/{t.W.PabloId}")));

        await OkAsync(MoveAsync(t.W, t.Viajes, t.Destino, pablo));
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.node.moved" && a.Outcome == "Succeeded");
        await ProblemAsync(await MoveAsync(t.W, t.Viajes, t.Destino, pablo), HttpStatusCode.NotFound, "node_not_found");
        await AssertConsistentAsync(host);
    }

    // Scenario (g): only delete is withdrawn.
    [Fact]
    public async Task Delete_withdrawn_after_authorizing_leaves_the_accepted_window_and_then_is_denied()
    {
        var after = new AfterAuthorize();
        await using var host = await StartAsync(fixture, after.Register);
        var t = await TreeAsync(host);
        var (pablo, pabloRoot) = await PabloAsync(t);
        await OkAsync(SetAceAsync(t, t.Viajes, t.W.PabloId, "read", "move", "delete"));
        after.Run("write", pabloRoot, () => OkAsync(SetAceAsync(t, t.Viajes, t.W.PabloId, "read", "move")));

        await OkAsync(MoveAsync(t.W, t.Viajes, pabloRoot, pablo));
        await AssertConsistentAsync(host);

        // Again, from a folder where the ACE has no delete, as it was left.
        var again = await FolderAsync(t.W, t.Lucia.Root, "Otra");
        await OkAsync(SetAceAsync(t, again, t.W.PabloId, "read", "move"));
        await ProblemAsync(await MoveAsync(t.W, again, pabloRoot, pablo), HttpStatusCode.Forbidden, "node_action_denied");
        var denied = (await AuditAsync(host)).Last(a => a.Action == "storage.access.denied");
        Assert.Equal(("Denied", "delete"), (denied.Outcome, denied.Details.GetProperty("action").GetString()));
        Assert.Equal(t.Lucia.Id, await SpaceOfAsync(host, again));
        await AssertConsistentAsync(host);
    }

    // Scenario (h): without delete the move is refused before the transaction, so it never waits for the tree.
    [Fact]
    public async Task A_move_without_delete_is_denied_without_waiting_for_the_tree_lock()
    {
        var pause = new Pause();
        await using var host = await StartAsync(fixture, pause.Register);
        var t = await TreeAsync(host);
        var (pablo, pabloRoot) = await PabloAsync(t);
        await OkAsync(SetAceAsync(t, t.Viajes, t.W.PabloId, "read", "write", "move"));

        var (trash, move, waited) = await RaceAsync(host, pause, StorageLockPoints.Tree,
            () => t.Send(HttpMethod.Delete, $"/api/nodes/{t.Year}"), () => MoveAsync(t.W, t.Viajes, pabloRoot, pablo));

        Assert.False(waited);
        await ProblemAsync(move, HttpStatusCode.Forbidden, "node_action_denied");
        await OkAsync(Task.FromResult(trash));
        Assert.Single(pause.Reached, r => r.Point == StorageLockPoints.Tree); // no retry
        await AssertConsistentAsync(host);
    }
}
