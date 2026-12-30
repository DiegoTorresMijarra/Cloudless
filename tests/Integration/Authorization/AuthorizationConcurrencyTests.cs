using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0093: the interleavings of authorization.md 7.10 and 5.4 over HTTP, real PostgreSQL and the real Host. The evaluator is stopped between its
/// two reads of the ancestors with a decorator of <see cref="IStorageQueries"/> that runs a callback right after the Nth call (the callback is the
/// concurrent change, awaited inline: no sleeps, no timing). Mutations are stopped with <see cref="IAclMutationHook"/>. The decorators only exist in
/// the tests: production has no evaluator hook.
/// </summary>
public sealed class AuthorizationConcurrencyTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const int Repeats = 20;

    /// <summary>Runs a callback after the Nth read of the ancestors of the target Node (the evaluator's reads) and records what happens inside a transaction.</summary>
    private sealed class Probe
    {
        private readonly object gate = new();
        private Guid target;
        private Func<int, Task>? afterAncestors;
        private int calls;

        /// <summary>While the callback runs, the calls of the requests it makes are not the evaluator's.</summary>
        private volatile bool suspended;

        private readonly AsyncLocal<string?> transaction = new();

        public ConcurrentQueue<string> InsideTransaction { get; } = new();

        public int Calls => Volatile.Read(ref calls);

        public void Arm(Guid node, Func<int, Task> after)
        {
            lock (gate)
            {
                target = node;
                afterAncestors = after;
                calls = 0;
            }
        }

        public void Disarm()
        {
            lock (gate)
                afterAncestors = null;
        }

        public void Clear() => InsideTransaction.Clear();

        public string? Transaction
        {
            get => transaction.Value;
            set => transaction.Value = value;
        }

        public void Note(string call)
        {
            if (transaction.Value is { } kind)
                InsideTransaction.Enqueue($"{kind}:{call}");
        }

        public async Task AfterAncestorsAsync(Guid node)
        {
            Func<int, Task>? callback;
            int index;
            lock (gate)
            {
                if (afterAncestors is null || target != node || suspended)
                    return;
                index = ++calls;
                callback = afterAncestors;
            }

            suspended = true;
            try
            {
                await callback(index);
            }
            finally
            {
                suspended = false;
            }
        }
    }

    private sealed class ProbedStorage(IStorageQueries inner, Probe probe) : IStorageQueries
    {
        public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => Run(nameof(ListActiveQuotaReservationsByScopeAsync), () => inner.ListActiveQuotaReservationsByScopeAsync(spaceId, userId, ct));
        public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => Run(nameof(GetVersionNodeIdAsync), () => inner.GetVersionNodeIdAsync(versionId, ct));
        private async Task<T> Run<T>(string name, Func<Task<T>> call)
        {
            probe.Note("storage." + name);
            return await call();
        }

        public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) => Run(nameof(GetNodeLocationAsync), () => inner.GetNodeLocationAsync(nodeId, ct));

        public async Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct)
        {
            var ids = await Run(nameof(GetAncestorIdsAsync), () => inner.GetAncestorIdsAsync(nodeId, ct));
            await probe.AfterAncestorsAsync(nodeId);
            return ids;
        }

        public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) => Run(nameof(IsInSubtreeAsync), () => inner.IsInSubtreeAsync(nodeId, roots, ct));

        public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) => Run(nameof(ListDeviceRootIdsAsync), () => inner.ListDeviceRootIdsAsync(deviceId, ct));

        public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => Run(nameof(GetUserStorageSummaryAsync), () => inner.GetUserStorageSummaryAsync(userId, ct));

        public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct) => Run(nameof(ListSpaceIdsOwnedByAsync), () => inner.ListSpaceIdsOwnedByAsync(ownerUserIds, ct));

        public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) => Run(nameof(GetSpaceSummaryAsync), () => inner.GetSpaceSummaryAsync(spaceId, ct));

    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) => inner.ListSubtreeNodeIdsAsync(rootId, cursor, limit, ct);

        public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => Run(nameof(GetNodeNamesAsync), () => inner.GetNodeNamesAsync(nodeIds, ct));

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => Run(nameof(GetAncestorIdsManyAsync), () => inner.GetAncestorIdsManyAsync(nodeIds, ct));

        public Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => Run(nameof(GetNodeLocationsManyAsync), () => inner.GetNodeLocationsManyAsync(nodeIds, ct));
    }

    private sealed class ProbedIdentity(IIdentityQueries inner, Probe probe) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            inner.GetAiCredentialLabelAsync(credential, ct);

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => inner.GetAiCredentialPrincipalAsync(credential, ct);
        private async Task<T> Run<T>(string name, Func<Task<T>> call)
        {
            probe.Note("identity." + name);
            return await call();
        }

        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Run(nameof(GetUserSummaryAsync), () => inner.GetUserSummaryAsync(userId, ct));

        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => Run(nameof(IsUserActiveAsync), () => inner.IsUserActiveAsync(userId, ct));

        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => Run(nameof(GetDeviceOwnerAsync), () => inner.GetDeviceOwnerAsync(deviceId, ct));

        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => Run(nameof(GetDeviceSummaryAsync), () => inner.GetDeviceSummaryAsync(deviceId, ct));

        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => Run(nameof(ListUsersAsync), () => inner.ListUsersAsync(filter, ct));

        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => Run(nameof(ListActiveDevicesAsync), () => inner.ListActiveDevicesAsync(skip, take, ct));
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => Run(nameof(ListAllDevicesAsync), () => inner.ListAllDevicesAsync(skip, take, ct));
    }

    /// <summary>Marks the calls made while a transaction or snapshot of Authorization is open (the outermost one names the kind).</summary>
    private sealed class ProbedUnitOfWork(IAuthorizationUnitOfWork inner, Probe probe) : IAuthorizationUnitOfWork
    {
        private async Task<T> Marked<T>(string kind, Func<Task<T>> call)
        {
            var outer = probe.Transaction;
            probe.Transaction ??= kind;
            try
            {
                return await call();
            }
            finally
            {
                probe.Transaction = outer;
            }
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => Marked("transaction", () => inner.ExecuteAsync(work, ct));

        public Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct) => Marked("snapshot", () => inner.ReadSnapshotAsync(read, ct));
    }

    private sealed class ScriptedHook : IAclMutationHook
    {
        private TaskCompletionSource reached = New();
        private TaskCompletionSource release = New();
        private AclMutationPoint? armed;
        private int fired;

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm(AclMutationPoint point)
        {
            reached = New();
            release = New();
            Volatile.Write(ref fired, 0);
            armed = point;
        }

        public Task Reached => reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        public void Release() => release.TrySetResult();

        public async Task ReachedAsync(AclMutationPoint point, Guid nodeId, CancellationToken ct)
        {
            if (armed == point && Interlocked.Exchange(ref fired, 1) == 0)
            {
                reached.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
            }
        }
    }

    private sealed class Rig(OidcTestHost host, string connectionString, Probe probe, ScriptedHook hook) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string ConnectionString { get; } = connectionString;
        public Probe Probe { get; } = probe;
        public ScriptedHook Hook { get; } = hook;

        public HttpClient Client(string bearer)
        {
            var client = Host.SecureClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            return client;
        }

        public async Task<(Guid Id, string Bearer)> UserAsync(string name, string role = "user")
        {
            var now = DateTimeOffset.UtcNow;
            var global = role switch { "superadmin" => DeviceCloud.Identity.Domain.GlobalRole.Superadmin, "admin" => DeviceCloud.Identity.Domain.GlobalRole.Admin, _ => DeviceCloud.Identity.Domain.GlobalRole.User };
            var user = User.Create(DeviceCloud.Identity.Domain.UserId.New(), UserName.Create(name), $"Display {name}", global, null, now);
            user.Activate(now);
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, CancellationToken.None);
            return (user.Id.Value, await Host.MintAsync("pwa", user.Id.Value, role: role));
        }

        public async Task<(Guid Space, Guid Root)> SpaceAsync(Guid owner)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            return (space.Id.Value, root.Id.Value);
        }

        public async Task<Guid> GroupAsync(string name, params Guid[] members)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var groups = scope.ServiceProvider.GetRequiredService<IGroupRepository>();
            var group = UserGroup.Create(Guid.NewGuid(), name, null, Guid.NewGuid(), DateTimeOffset.UtcNow);
            await groups.AddAsync(group, CancellationToken.None);
            foreach (var member in members)
                await groups.AddMemberAsync(group.Id, member, member, DateTimeOffset.UtcNow, CancellationToken.None);
            return group.Id;
        }

        public async Task AssignToUserAsync(Guid admin, Guid user)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var assignment = AdminAssignment.Create(admin, AccessRole.Admin, AdminTargetType.User, user, AccessRole.User, AdminAssignmentOrigin.Manual);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IAdminAssignmentRepository>().AddAsync(assignment, CancellationToken.None));
        }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public Task<long> CountAsync(string table, string where = "TRUE") =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".{table} WHERE {where}");

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync()
    {
        var database = $"authc_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = fixture.ConnectionStringFor(database);
        var probe = new Probe();
        var hook = new ScriptedHook();
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services =>
            {
                services.AddSingleton<IAclMutationHook>(hook);
                Decorate<IStorageQueries>(services, (inner, _) => new ProbedStorage(inner, probe));
                Decorate<IIdentityQueries>(services, (inner, _) => new ProbedIdentity(inner, probe));
                Decorate<IAuthorizationUnitOfWork>(services, (inner, _) => new ProbedUnitOfWork(inner, probe));
            });
        return new Rig(host, connectionString, probe, hook);
    }

    /// <summary>Replaces the registration of <typeparamref name="T"/> with a decorator over the instance the Host would have built (the implementations may be internal).</summary>
    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap) where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.Add(new ServiceDescriptor(typeof(T), sp =>
        {
            var inner = original.ImplementationFactory is { } factory ? (T)factory(sp)
                : original.ImplementationInstance is { } instance ? (T)instance
                : (T)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
            return wrap(inner, sp);
        }, original.Lifetime));
    }

    // ---- HTTP helpers ----

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    private static async Task<Guid> FolderAsync(HttpClient client, Guid parent, string name)
    {
        var response = await client.PostAsJsonAsync($"/api/nodes/{parent}/folders", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client, Guid node) => client.GetAsync($"/api/nodes/{node}");

    private static async Task MoveAsync(HttpClient client, Guid node, Guid parent)
    {
        var response = await client.PatchAsJsonAsync($"/api/nodes/{node}", new { parentId = parent });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid node, string type, Guid principal, string[] allow) =>
        client.PutAsJsonAsync($"/api/nodes/{node}/acl/entries/{type}/{principal}", new { allow, deny = Array.Empty<string>() });

    private static async Task GrantAsync(HttpClient client, Guid node, Guid user, params string[] allow)
    {
        var response = await PutAsync(client, node, "user", user, allow);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task RevokeAsync(HttpClient client, Guid node, Guid user)
    {
        var response = await client.DeleteAsync($"/api/nodes/{node}/acl/entries/user/{user}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task SetInheritanceAsync(HttpClient client, Guid node, bool inherit)
    {
        var response = await client.PutAsJsonAsync($"/api/nodes/{node}/acl/inheritance", new { inherit });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>The tree of most scenarios: root, folders A and B, and X under A; the user <c>pablo</c> reads A (and so X) through an inherited ACE.</summary>
    private sealed record Tree(Rig Rig, HttpClient Owner, HttpClient Reader, Guid OwnerId, Guid ReaderId, Guid Root, Guid A, Guid B, Guid X);

    private static async Task<Tree> TreeAsync(Rig rig)
    {
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (_, root) = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var a = await FolderAsync(owner, root, "A");
        var b = await FolderAsync(owner, root, "B");
        var x = await FolderAsync(owner, a, "X");
        await GrantAsync(owner, a, pablo, "read");
        var reader = rig.Client(pabloBearer);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(reader, x)).StatusCode);
        return new Tree(rig, owner, reader, lucia, pablo, root, a, b, x);
    }

    // Escenario: mover un Nodo mientras se evalúa no mezcla estados (20 veces)
    [Fact]
    public async Task Moving_the_Node_between_the_two_reads_of_the_ancestors_is_repeated_and_the_result_is_Denied_never_Allowed()
    {
        await using var rig = await StartAsync();
        var t = await TreeAsync(rig);

        for (var i = 0; i < Repeats; i++)
        {
            rig.Probe.Arm(t.X, async call =>
            {
                if (call == 1)
                    await MoveAsync(t.Owner, t.X, t.B);
            });
            var response = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();

            await AssertCodeAsync(response, HttpStatusCode.NotFound, "node_not_found");
            Assert.Equal(4, rig.Probe.Calls);
            await MoveAsync(t.Owner, t.X, t.A);
        }
    }

    // Escenario: un movimiento continuo agota los reintentos y responde 503 (20 veces)
    [Fact]
    public async Task A_Node_that_keeps_moving_exhausts_the_attempts_and_the_answer_is_a_503_authorization_busy_with_Retry_After()
    {
        await using var rig = await StartAsync();
        var t = await TreeAsync(rig);

        for (var i = 0; i < Repeats; i++)
        {
            var moves = 0;
            rig.Probe.Arm(t.X, async call =>
            {
                if (call % 2 == 1)
                {
                    moves++;
                    await MoveAsync(t.Owner, t.X, moves % 2 == 1 ? t.B : t.A);
                }
            });
            var response = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();

            await AssertCodeAsync(response, HttpStatusCode.ServiceUnavailable, "authorization_busy");
            Assert.True(response.Headers.Contains("Retry-After"));
            Assert.Equal(6, rig.Probe.Calls);
            Assert.Equal(3, moves);
            await MoveAsync(t.Owner, t.X, t.A);
        }
    }

    // Escenario: revocar mientras se evalúa; confirmada antes de la instantánea, Denied; después, Allowed
    [Fact]
    public async Task A_revocation_confirmed_before_the_snapshot_is_Denied_and_one_confirmed_after_it_is_Allowed()
    {
        await using var rig = await StartAsync();
        var t = await TreeAsync(rig);

        for (var i = 0; i < Repeats; i++)
        {
            rig.Probe.Arm(t.X, async call =>
            {
                if (call == 1)
                    await RevokeAsync(t.Owner, t.A, t.ReaderId);
            });
            var before = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();
            await AssertCodeAsync(before, HttpStatusCode.NotFound, "node_not_found");
            await GrantAsync(t.Owner, t.A, t.ReaderId, "read");

            rig.Probe.Arm(t.X, async call =>
            {
                if (call == 2)
                    await RevokeAsync(t.Owner, t.A, t.ReaderId);
            });
            var after = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            await AssertCodeAsync(await ReadAsync(t.Reader, t.X), HttpStatusCode.NotFound, "node_not_found");
            await GrantAsync(t.Owner, t.A, t.ReaderId, "read");
        }
    }

    // Escenario: se mueve un Nodo con la marca «sin herencia» mientras se corta o se restablece la herencia
    [Fact]
    public async Task Moving_a_Node_while_its_inheritance_is_cut_or_restored_gives_the_result_of_one_instant()
    {
        await using var rig = await StartAsync();
        var t = await TreeAsync(rig);

        for (var i = 0; i < Repeats; i++)
        {
            // Cut and move between the reads: the new path has no ACE for the reader and the mark hides the old one: Denied.
            rig.Probe.Arm(t.X, async call =>
            {
                if (call == 1)
                {
                    await SetInheritanceAsync(t.Owner, t.X, false);
                    await MoveAsync(t.Owner, t.X, t.B);
                }
            });
            var cut = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();
            await AssertCodeAsync(cut, HttpStatusCode.NotFound, "node_not_found");

            // The Node keeps its mark under B; restoring it while it moves back under A gives the ACE of A: Allowed.
            rig.Probe.Arm(t.X, async call =>
            {
                if (call == 1)
                {
                    await SetInheritanceAsync(t.Owner, t.X, true);
                    await MoveAsync(t.Owner, t.X, t.A);
                }
            });
            var restored = await ReadAsync(t.Reader, t.X);
            rig.Probe.Disarm();
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            Assert.Equal(4, rig.Probe.Calls);
        }
    }

    // Escenario: cambia el propietario mientras se evalúa; la decisión es la del propietario del instante inicial
    [Fact]
    public async Task Changing_the_owner_during_the_evaluation_decides_with_the_owner_of_the_start_and_the_next_read_sees_the_new_one()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var (ana, anaBearer) = await rig.UserAsync("ana", "admin");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        await rig.AssignToUserAsync(ana, lucia);
        var admin = rig.Client(rootBearer);
        var created = await admin.PostAsJsonAsync("/api/spaces", new { name = "Familia", ownerUserId = lucia });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await BodyAsync(created);
        var space = body.GetProperty("id").GetGuid();
        var root = body.GetProperty("rootNodeId").GetGuid();
        var assigned = rig.Client(anaBearer);

        for (var i = 0; i < Repeats; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await ReadAsync(assigned, root)).StatusCode);
            rig.Probe.Arm(root, async call =>
            {
                if (call == 1)
                    Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/spaces/{space}/owner", new { ownerUserId = pablo })).StatusCode);
            });
            var during = await ReadAsync(assigned, root);
            rig.Probe.Disarm();

            Assert.Equal(HttpStatusCode.OK, during.StatusCode);
            await AssertCodeAsync(await ReadAsync(assigned, root), HttpStatusCode.NotFound, "node_not_found");
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/spaces/{space}/owner", new { ownerUserId = lucia })).StatusCode);
        }
    }

    // Escenario: se retira la asignación entre dos lecturas
    [Fact]
    public async Task An_assignment_withdrawn_between_two_reads_gives_404_node_not_found_on_the_second_one()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (ana, anaBearer) = await rig.UserAsync("ana", "admin");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (_, root) = await rig.SpaceAsync(lucia);
        var admin = rig.Client(rootBearer);
        var assigned = rig.Client(anaBearer);
        _ = luciaBearer;

        for (var i = 0; i < Repeats; i++)
        {
            await rig.AssignToUserAsync(ana, lucia);
            Assert.Equal(HttpStatusCode.OK, (await ReadAsync(assigned, root)).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/admins/{ana}/assignments/users/{lucia}")).StatusCode);

            await AssertCodeAsync(await ReadAsync(assigned, root), HttpStatusCode.NotFound, "node_not_found");
        }
    }

    // Escenario: se quita al usuario de un grupo mientras SetAce está parado dentro de la transacción (20 veces)
    [Fact]
    public async Task Removing_the_actor_from_the_group_while_SetAce_is_stopped_inside_the_transaction_is_the_serial_order_remove_then_set()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (marta, martaBearer) = await rig.UserAsync("marta");
        var (ana, _) = await rig.UserAsync("ana");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (_, root) = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var actor = rig.Client(martaBearer);
        var admin = rig.Client(rootBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        var group = await rig.GroupAsync("Editores", marta);
        Assert.True((await PutAsync(owner, fotos, "group", group, ["read", "share"])).IsSuccessStatusCode);

        for (var i = 0; i < Repeats; i++)
        {
            rig.Hook.Arm(AclMutationPoint.InsideTransaction);
            var set = PutAsync(actor, fotos, "user", ana, ["read"]);
            await rig.Hook.Reached;
            var removed = await admin.DeleteAsync($"/api/admin/groups/{group}/members/{marta}");
            rig.Hook.Release();
            var response = await set;

            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            await AssertCodeAsync(response, HttpStatusCode.NotFound, "node_not_found");
            Assert.Equal(0, await rig.CountAsync("aces", $"\"UserId\" = '{ana}'"));
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/admin/groups/{group}/members/{marta}", null)).StatusCode);
        }
    }

    [Fact]
    public async Task Removing_the_actor_from_the_group_while_SetAce_is_stopped_before_the_commit_is_the_serial_order_set_then_remove()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (marta, martaBearer) = await rig.UserAsync("marta");
        var (ana, _) = await rig.UserAsync("ana");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (_, root) = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var actor = rig.Client(martaBearer);
        var admin = rig.Client(rootBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        var group = await rig.GroupAsync("Editores", marta);
        Assert.True((await PutAsync(owner, fotos, "group", group, ["read", "share"])).IsSuccessStatusCode);

        for (var i = 0; i < Repeats; i++)
        {
            rig.Hook.Arm(AclMutationPoint.BeforeCommit);
            var set = PutAsync(actor, fotos, "user", ana, ["read"]);
            await rig.Hook.Reached;
            var removal = admin.DeleteAsync($"/api/admin/groups/{group}/members/{marta}");
            var removed = await removal.WaitAsync(TimeSpan.FromSeconds(30));
            rig.Hook.Release();
            var response = await set;

            // The removal does not wait for SetAce (it holds no lock of the member), so the serial order is: SetAce first, then the removal.
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.True(response.IsSuccessStatusCode);
            Assert.Equal(1, await rig.CountAsync("aces", $"\"UserId\" = '{ana}'"));
            await RevokeAsync(owner, fotos, ana);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/admin/groups/{group}/members/{marta}", null)).StatusCode);
        }
    }

    // Escenario: ninguna transacción de Authorization queda abierta durante una llamada a otro módulo, salvo la doble lectura previa al commit
    [Fact]
    public async Task No_call_to_Storage_or_Identity_is_made_inside_an_Authorization_transaction_except_the_double_read_before_the_commit()
    {
        await using var rig = await StartAsync();
        var t = await TreeAsync(rig);
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (ana, _) = await rig.UserAsync("ana");
        var group = await rig.GroupAsync("Primos");
        var admin = rig.Client(rootBearer);
        _ = admin;

        rig.Probe.Clear();
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(t.Reader, t.X)).StatusCode);
        Assert.Empty(rig.Probe.InsideTransaction);

        var allowed = new[] { "transaction:storage.GetAncestorIdsAsync", "transaction:storage.GetNodeLocationAsync" };
        var operations = new (string Name, Func<Task> Run)[]
        {
            ("SetAce user", () => GrantAsync(t.Owner, t.X, ana, "read")),
            ("SetAce group", async () => Assert.True((await PutAsync(t.Owner, t.X, "group", group, ["read"])).IsSuccessStatusCode)),
            ("RemoveAce", () => RevokeAsync(t.Owner, t.X, ana)),
            ("SetInheritance cut", () => SetInheritanceAsync(t.Owner, t.X, false)),
            ("SetInheritance restore", () => SetInheritanceAsync(t.Owner, t.X, true)),
        };
        foreach (var (name, run) in operations)
        {
            rig.Probe.Clear();
            await run();
            var inside = rig.Probe.InsideTransaction.ToArray();
            Assert.True(inside.SequenceEqual(allowed),
                $"{name}: calls with the transaction open: {string.Join(", ", inside)}");
        }
    }
}
