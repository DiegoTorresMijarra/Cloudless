using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0097: concurrency of the edition of an ACL (authorization.md 7.1, 7.4 and 7.10) over HTTP, real PostgreSQL and the real Host. The interleavings
/// are forced with <see cref="IAclMutationHook"/> (a mutation stopped at a known point) and with <c>pg_stat_activity</c> (<c>wait_event_type = 'Lock'</c>),
/// never with sleeps; the ones that can flake run 20 times.
/// </summary>
public sealed class AclConcurrencyTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const int Repeats = 20;

    /// <summary>Stops the first mutation that reaches the armed point until the test releases it.</summary>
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

    private sealed class Rig(OidcTestHost host, string connectionString, ScriptedHook hook) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string ConnectionString { get; } = connectionString;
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
            var user = User.Create(DeviceCloud.Identity.Domain.UserId.New(), UserName.Create(name), $"Display {name}", role == "user" ? GlobalRole.User : GlobalRole.Superadmin, null, now);
            user.Activate(now);
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, CancellationToken.None);
            return (user.Id.Value, await Host.MintAsync("pwa", user.Id.Value, role: role));
        }

        /// <summary>A shared Space of <paramref name="owner"/>; returns its root Node.</summary>
        public async Task<Guid> SpaceAsync(Guid owner)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            return root.Id.Value;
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

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public Task<long> CountAsync(string table, string where = "TRUE") =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".{table} WHERE {where}");

        /// <summary>Waits until some statement of the database waits for a lock (a deterministic barrier: no sleeps).</summary>
        public async Task WaitForLockWaitAsync(Task? mustStillRun = null)
        {
            var database = new NpgsqlConnectionStringBuilder(ConnectionString).Database;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (await ScalarAsync<long>($"SELECT count(*) FROM pg_stat_activity WHERE datname = '{database}' AND wait_event_type = 'Lock'") == 0)
            {
                Assert.False(mustStillRun?.IsCompleted ?? false, "the statement finished without waiting for the lock");
                Assert.True(DateTime.UtcNow < deadline, "no statement waited for a lock");
            }
        }

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync(Dictionary<string, string>? extra = null)
    {
        var database = $"aclc_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var hook = new ScriptedHook();
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (key, value) in extra ?? [])
            settings[key] = value;
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: settings,
            configureServices: services => services.AddSingleton<IAclMutationHook>(hook));
        return new Rig(host, connectionString, hook);
    }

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

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid node, string type, Guid principal, string[] allow, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nodes/{node}/acl/entries/{type}/{principal}") { Content = JsonContent.Create(new { allow, deny = Array.Empty<string>() }) };
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> DeleteAceAsync(HttpClient client, Guid node, string type, Guid principal, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/nodes/{node}/acl/entries/{type}/{principal}");
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    private static async Task<string> ETagAsync(HttpClient client, Guid node)
    {
        var response = await client.GetAsync($"/api/nodes/{node}/acl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.ETag!.Tag;
    }

    private static Task<HttpResponseMessage> DeleteGroupAsync(HttpClient client, Guid group) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/groups/{group}") { Content = JsonContent.Create(new { confirm = true }) });

    // Escenario: límite de mutaciones concurrentes de ACL (authorization.md 7.10)
    [Fact]
    public async Task A_mutation_waiting_for_a_slot_longer_than_the_timeout_is_a_503_with_Retry_After()
    {
        await using var rig = await StartAsync(new() { ["Authorization:MaxConcurrentAclMutations"] = "1", ["Authorization:AclMutationQueueTimeout"] = "00:00:01" });
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var client = rig.Client(luciaBearer);

        rig.Hook.Arm(AclMutationPoint.InsideTransaction);
        var first = PutAsync(client, root, "user", pablo, ["read"]);
        await rig.Hook.Reached;
        var second = await PutAsync(client, root, "user", marta, ["read"]);
        rig.Hook.Release();

        await AssertCodeAsync(second, HttpStatusCode.ServiceUnavailable, "authorization_busy");
        Assert.True(second.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.Created, (await first).StatusCode);
    }

    [Fact]
    public async Task A_mutation_waiting_for_a_slot_proceeds_when_the_first_one_releases_it()
    {
        await using var rig = await StartAsync(new() { ["Authorization:MaxConcurrentAclMutations"] = "1", ["Authorization:AclMutationQueueTimeout"] = "00:00:30" });
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var client = rig.Client(luciaBearer);
        var limiter = rig.Host.Factory.Services.GetRequiredService<DeviceCloud.Authorization.Application.Acl.AclMutationLimiter>();

        rig.Hook.Arm(AclMutationPoint.InsideTransaction);
        var first = PutAsync(client, root, "user", pablo, ["read"]);
        await rig.Hook.Reached;
        var second = PutAsync(client, root, "user", marta, ["read"]);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (limiter.Waiting == 0)
        {
            Assert.False(second.IsCompleted, "the second mutation did not wait for a slot");
            Assert.True(DateTime.UtcNow < deadline, "the second mutation never queued");
            await Task.Yield();
        }
        rig.Hook.Release();

        Assert.Equal(HttpStatusCode.Created, (await first).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await second).StatusCode);
    }

    // Escenario: edición concurrente con el mismo ETag
    [Fact]
    public async Task Two_edits_with_the_same_ETag_the_first_wins_and_the_second_is_a_412()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        var etag = await ETagAsync(owner, fotos);

        var first = await PutAsync(owner, fotos, "user", pablo, ["read"], etag);
        var second = await PutAsync(owner, fotos, "user", marta, ["read"], etag);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await AssertCodeAsync(second, HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
        Assert.Equal(1, await rig.CountAsync("aces"));
    }

    // Escenario: la revocación y la herencia también exigen el If-Match vigente; un ETag que no se entiende no coincide
    [Fact]
    public async Task A_stale_If_Match_also_stops_the_removal_and_the_inheritance_change_and_the_current_one_lets_them_pass()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        var stale = await ETagAsync(owner, fotos);
        Assert.Equal(HttpStatusCode.Created, (await PutAsync(owner, fotos, "user", pablo, ["read"])).StatusCode);

        await AssertCodeAsync(await DeleteAceAsync(owner, fotos, "user", pablo, stale), HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
        await AssertCodeAsync(await DeleteAceAsync(owner, fotos, "user", pablo, "garbage"), HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
        var cut = new HttpRequestMessage(HttpMethod.Put, $"/api/nodes/{fotos}/acl/inheritance") { Content = JsonContent.Create(new { inherit = false }) };
        cut.Headers.TryAddWithoutValidation("If-Match", stale);
        await AssertCodeAsync(await owner.SendAsync(cut), HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
        Assert.Equal(1, await rig.CountAsync("aces"));
        Assert.Equal(0, await rig.CountAsync("node_acls", "\"InheritanceCut\""));

        var current = await ETagAsync(owner, fotos);
        Assert.Equal(HttpStatusCode.OK, (await DeleteAceAsync(owner, fotos, "user", pablo, current)).StatusCode);
    }

    // Escenario: borrar el grupo «Primos» cambia el ETag de la ACL afectada
    [Fact]
    public async Task Deleting_a_group_changes_the_ETag_of_the_affected_ACL_and_a_PUT_with_the_old_one_is_a_412()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (marta, _) = await rig.UserAsync("marta");
        var rootNode = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var fotos = await FolderAsync(owner, rootNode, "Fotos");
        var primos = await rig.GroupAsync("Primos");
        Assert.Equal(HttpStatusCode.Created, (await PutAsync(owner, fotos, "group", primos, ["read"])).StatusCode);
        var before = await ETagAsync(owner, fotos);

        var deleted = await DeleteGroupAsync(rig.Client(rootBearer), primos);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.NotEqual(before, await ETagAsync(owner, fotos));
        await AssertCodeAsync(await PutAsync(owner, fotos, "user", marta, ["read"], before), HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
    }

    // Escenario: permiso denegado con un If-Match válido (o no): 403, no 412
    [Fact]
    public async Task A_denied_actor_gets_a_403_before_the_If_Match_is_looked_at()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, pabloBearer) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var fotos = await FolderAsync(rig.Client(luciaBearer), root, "Fotos");
        var etag = await ETagAsync(rig.Client(luciaBearer), fotos);

        var matching = await PutAsync(rig.Client(pabloBearer), fotos, "user", marta, ["read"], etag);
        var stale = await PutAsync(rig.Client(pabloBearer), fotos, "user", marta, ["read"], "\"99\"");

        await AssertCodeAsync(matching, HttpStatusCode.Forbidden, "node_action_denied");
        await AssertCodeAsync(stale, HttpStatusCode.Forbidden, "node_action_denied");
    }

    // Escenario: se borra el grupo mientras SetAce está parado dentro de la transacción (20 veces)
    [Fact]
    public async Task Deleting_a_group_while_SetAce_is_stopped_inside_the_transaction_gives_404_principal_not_found_and_leaves_no_ACE()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var admin = rig.Client(rootBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");

        for (var i = 0; i < Repeats; i++)
        {
            var group = await rig.GroupAsync($"Primos{i}");
            rig.Hook.Arm(AclMutationPoint.InsideTransaction);
            var put = PutAsync(owner, fotos, "group", group, ["read"]);
            await rig.Hook.Reached;

            var deleted = await DeleteGroupAsync(admin, group);
            rig.Hook.Release();
            var response = await put;

            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            await AssertCodeAsync(response, HttpStatusCode.NotFound, "principal_not_found");
            Assert.Equal(0, await rig.CountAsync("aces", $"\"GroupId\" = '{group}'"));
        }
    }

    // Escenario: el Nodo se mueve mientras SetAce está parado justo antes del commit (20 veces)
    [Fact]
    public async Task Moving_the_Node_while_SetAce_is_stopped_before_the_commit_repeats_it_with_the_new_path_and_it_is_a_403()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var pabloClient = rig.Client(pabloBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        Assert.Equal(HttpStatusCode.Created, (await PutAsync(owner, fotos, "user", pablo, ["read", "share"])).StatusCode);

        for (var i = 0; i < Repeats; i++)
        {
            var year = await FolderAsync(owner, fotos, $"y{i}");
            rig.Hook.Arm(AclMutationPoint.BeforeCommit);
            var put = PutAsync(pabloClient, year, "user", marta, ["read"]);
            await rig.Hook.Reached;

            var moved = await owner.PatchAsJsonAsync($"/api/nodes/{year}", new { parentId = root });
            rig.Hook.Release();
            var response = await put;

            Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
            await AssertCodeAsync(response, HttpStatusCode.Forbidden, "node_action_denied");
            Assert.Equal(0, await rig.CountAsync("aces", $"\"NodeId\" = '{year}'"));
        }
    }

    // El camino no deja de cambiar: agotados los intentos de la doble lectura, 503 authorization_busy y nada escrito
    [Fact]
    public async Task When_the_path_changed_and_no_attempt_is_left_the_answer_is_a_503_authorization_busy_and_nothing_is_written()
    {
        await using var rig = await StartAsync(new() { ["Authorization:AncestorRecheckAttempts"] = "1" });
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");
        var year = await FolderAsync(owner, fotos, "2026");
        var archivo = await FolderAsync(owner, root, "Archivo");
        rig.Hook.Arm(AclMutationPoint.BeforeCommit);
        var put = PutAsync(owner, year, "user", pablo, ["read"]);
        await rig.Hook.Reached;

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/nodes/{year}", new { parentId = archivo })).StatusCode);
        rig.Hook.Release();

        await AssertCodeAsync(await put, HttpStatusCode.ServiceUnavailable, "authorization_busy");
        Assert.Equal(0, await rig.CountAsync("aces"));
    }

    // Intercalado: dos ediciones con el mismo ETag; la segunda espera el bloqueo de la ACL y, al entrar, ve otra versión (20 veces)
    [Fact]
    public async Task A_second_edit_waiting_on_the_ACL_lock_with_the_same_ETag_is_a_412_once_the_first_commits()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var (marta, _) = await rig.UserAsync("marta");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);

        for (var i = 0; i < Repeats; i++)
        {
            var folder = await FolderAsync(owner, root, $"f{i}");
            var etag = await ETagAsync(owner, folder);
            rig.Hook.Arm(AclMutationPoint.BeforeCommit);
            var first = PutAsync(owner, folder, "user", pablo, ["read"], etag);
            await rig.Hook.Reached;
            var second = PutAsync(owner, folder, "user", marta, ["read"], etag);

            await rig.WaitForLockWaitAsync(second);
            rig.Hook.Release();
            var firstResponse = await first;
            var secondResponse = await second;

            Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
            await AssertCodeAsync(secondResponse, HttpStatusCode.PreconditionFailed, "acl_version_mismatch");
            Assert.Equal(1, await rig.CountAsync("aces", $"\"NodeId\" = '{folder}'"));
        }
    }

    // Intercalado: se borra el grupo mientras SetAce lo tiene bloqueado (FOR KEY SHARE); el borrado espera, la ACE nueva cae en cascada (20 veces)
    [Fact]
    public async Task Deleting_a_group_waits_for_a_SetAce_holding_it_and_then_removes_the_new_ACE_in_cascade_without_errors()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var root = await rig.SpaceAsync(lucia);
        var owner = rig.Client(luciaBearer);
        var admin = rig.Client(rootBearer);
        var fotos = await FolderAsync(owner, root, "Fotos");

        for (var i = 0; i < Repeats; i++)
        {
            var group = await rig.GroupAsync($"Primos{i}");
            rig.Hook.Arm(AclMutationPoint.BeforeCommit);
            var put = PutAsync(owner, fotos, "group", group, ["read"]);
            await rig.Hook.Reached;
            var delete = DeleteGroupAsync(admin, group);

            await rig.WaitForLockWaitAsync(delete);
            rig.Hook.Release();
            var putResponse = await put;
            var deleteResponse = await delete;

            Assert.True((int)putResponse.StatusCode < 500, $"SetAce answered {(int)putResponse.StatusCode}");
            Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
            Assert.Equal(0, await rig.CountAsync("aces", $"\"GroupId\" = '{group}'"));
            Assert.Equal(0, await rig.CountAsync("user_groups", $"\"Id\" = '{group}'"));
        }
    }
}
