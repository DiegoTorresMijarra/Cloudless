using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using StorageNode = DeviceCloud.Storage.Domain.Node;
using StorageNodeId = DeviceCloud.Storage.Domain.NodeId;
using StorageNodeKind = DeviceCloud.Storage.Domain.NodeKind;
using StorageNodeName = DeviceCloud.Storage.Domain.NodeName;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0143 (storage.md 12.1): moving Nodes between Spaces with the real Host, PostgreSQL and the authorization of E3.</summary>
public sealed class CrossSpaceMoveEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    internal static async Task<OidcTestHost> StartAsync(IdentityDatabaseFixture fixture, Action<IServiceCollection>? services = null, Dictionary<string, string>? settings = null)
    {
        var database = $"cross_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        settings ??= [];
        settings["Identity:RateLimitPerMinute"] = "1000";
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings, configureServices: services);
    }

    internal sealed record Space(Guid Id, Guid Root);

    internal sealed record World(OidcTestHost Host, string Root, string Lucia, Guid LuciaId, Guid PabloId, Guid MartaId, string Marta);

    internal static async Task<World> WorldAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var marta = await SeedUserAsync(host, "marta", IdentityRole.Admin);
        return new World(host, await LoginAsync(host, "root"), await LoginAsync(host, "lucia"), lucia.Value, pablo.Value, marta.Value, await LoginAsync(host, "marta"));
    }

    internal static async Task<Space> SpaceAsync(World w, string name, Guid owner)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, w.Root);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new Space(body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    internal static async Task OkAsync(Task<HttpResponseMessage> call)
    {
        var response = await call;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    internal static Task QuotaAsync(World w, Space space, long quota) =>
        OkAsync(SendAsync(w.Host, HttpMethod.Put, $"/api/spaces/{space.Id}/quota", new { quotaBytes = quota }, w.Root));

    internal static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Root);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    internal static CurrentPrincipal AsUser(Guid user) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    internal static async Task<CommitVersionResult> CommitAsync(OidcTestHost host, Guid user, Guid parent, string name, int size, int seed)
    {
        var content = new byte[size];
        new Random(seed).NextBytes(content);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default);
        return await ingestion.CommitVersionAsync(AsUser(user), new CommitVersionRequest(parent, name, hash, content.Length, DateTimeOffset.UtcNow, null), default);
    }

    internal static async Task<Guid> FileAsync(World w, Guid owner, Guid parent, string name, int size, int seed) =>
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(w.Host, owner, parent, name, size, seed)).NodeId;

    internal static Task<HttpResponseMessage> MoveAsync(World w, Guid node, Guid parent, string? bearer = null, bool confirm = false) =>
        SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{node}", new { parentId = parent, confirm }, bearer ?? w.Lucia);

    internal static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await JsonAsync(response);
        Assert.Equal((status, code), (response.StatusCode, body.GetProperty("code").GetString()));
        return body;
    }

    internal static async Task<long> UsedAsync(World w, Space space) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{space.Id}", null, w.Root))).GetProperty("usedBytes").GetInt64();

    internal sealed record Entry(string Action, string Outcome, Guid? SpaceId, JsonElement Details);

    internal static async Task<List<Entry>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var details = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
            return new Entry(e.Action, details.GetProperty("outcome").GetString()!, e.SpaceId, details.TryGetProperty("data", out var data) ? data : details);
        }).ToList();
    }

    internal static async Task<T> SqlAsync<T>(OidcTestHost host, FormattableString sql)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return (await db.Database.SqlQuery<T>(sql).ToListAsync())[0];
    }

    internal static async Task ExecuteAsync(OidcTestHost host, FormattableString sql)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<StorageDbContext>().Database.ExecuteSqlAsync(sql);
    }

    /// <summary>NodeClosure is exactly what ParentId says, and no Node is in another Space than its parent.</summary>
    internal static async Task AssertTreeAsync(OidcTestHost host)
    {
        Assert.Equal(0, await SqlAsync<int>(host, $"""
            WITH RECURSIVE t AS (
                SELECT "Id" AS a, "Id" AS d, 0 AS depth FROM storage.nodes
                UNION ALL SELECT t.a, n."Id", t.depth + 1 FROM t JOIN storage.nodes n ON n."ParentId" = t.d),
            c AS (SELECT "AncestorId" AS a, "DescendantId" AS d, "Depth" AS depth FROM storage.node_closure)
            SELECT count(*)::int AS "Value" FROM ((SELECT * FROM t EXCEPT SELECT * FROM c) UNION ALL (SELECT * FROM c EXCEPT SELECT * FROM t)) x
            """));
        Assert.Equal(0, await SqlAsync<int>(host, $"""SELECT count(*)::int AS "Value" FROM storage.nodes n JOIN storage.nodes p ON p."Id" = n."ParentId" WHERE n."SpaceId" <> p."SpaceId" """));
    }

    internal static Task<Guid> SpaceOfAsync(OidcTestHost host, Guid node) =>
        SqlAsync<Guid>(host, $"""SELECT "SpaceId" AS "Value" FROM storage.nodes WHERE "Id" = {node}""");

    internal static async Task<string> TokenAsync(OidcTestHost host, Guid user, Guid[] scopeNodes, params string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new UserId(user), TokenKind.ApiKey, "limitado", generated.Prefix, generated.Hash,
                DeviceCloud.Identity.Domain.TokenScope.Create(scopeNodes, actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    internal static async Task<Guid> AddAsync(OidcTestHost host, Guid parentId, StorageNodeKind kind, params string[] names)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var parent = (await nodes.LockParentForInsertAsync(new StorageNodeId(parentId), ct))!;
            var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var last = Guid.Empty;
            foreach (var name in names)
            {
                var node = StorageNode.CreateChild(StorageNodeId.New(), kind, StorageNodeName.Create(name), parent, ancestors, 128,
                    kind == StorageNodeKind.DeviceRoot ? new DeviceCloud.Storage.Domain.DeviceId(Guid.NewGuid()) : null, DateTimeOffset.UtcNow);
                await nodes.AddAsync(node, ct);
                last = node.Id.Value;
            }
            return last;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task A_folder_moves_with_its_trashed_Nodes_and_the_usage_of_both_Spaces_follows_without_drift()
    {
        await using var host = await StartAsync(fixture);
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var fotos = await SpaceAsync(w, "Fotos familia", w.LuciaId);
        await QuotaAsync(w, lucia, 10_000);
        await QuotaAsync(w, fotos, 5_000);
        await FileAsync(w, w.LuciaId, lucia.Root, "otro.bin", 500, 1);
        await FileAsync(w, w.LuciaId, fotos.Root, "ya.bin", 1000, 2);
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        var sub = await FolderAsync(w, viajes, "Roma");
        var file = await FileAsync(w, w.LuciaId, sub, "a.jpg", 1300, 3);
        await FileAsync(w, w.LuciaId, sub, "a.jpg", 100, 4); // a second Version counts too
        var trashed = await FileAsync(w, w.LuciaId, viajes, "vieja.jpg", 200, 5);
        await OkAsync(SendAsync(host, HttpMethod.Delete, $"/api/nodes/{trashed}", null, w.Lucia));
        var userUsed = await SqlAsync<long>(host, $"""SELECT "UsedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = 'User' AND "ScopeId" = {w.LuciaId}""");

        var moved = await MoveAsync(w, viajes, fotos.Root);

        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        foreach (var node in new[] { viajes, sub, file, trashed })
            Assert.Equal(fotos.Id, await SpaceOfAsync(host, node));
        await AssertTreeAsync(host);
        Assert.Equal((500L, 2600L), (await UsedAsync(w, lucia), await UsedAsync(w, fotos)));
        Assert.Equal(userUsed, await SqlAsync<long>(host, $"""SELECT "UsedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = 'User' AND "ScopeId" = {w.LuciaId}"""));
        var audit = await AuditAsync(host);
        var outEntry = Assert.Single(audit, a => a.Action == "storage.node.moved");
        var inEntry = Assert.Single(audit, a => a.Action == "storage.node.moved_in");
        Assert.Equal((lucia.Id, fotos.Id), (outEntry.SpaceId!.Value, inEntry.SpaceId!.Value));
        Assert.Equal("true", outEntry.Details.GetProperty("crossSpace").GetString());

        await OkAsync(MoveAsync(w, viajes, lucia.Root));
        await OkAsync(MoveAsync(w, viajes, fotos.Root));
        await AssertTreeAsync(host);
        Assert.Equal((500L, 2600L), (await UsedAsync(w, lucia), await UsedAsync(w, fotos)));
    }

    [Fact]
    public async Task The_quota_of_the_destination_counts_reservations_and_both_counters_recompute_their_thresholds()
    {
        await using var host = await StartAsync(fixture);
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var fotos = await SpaceAsync(w, "Fotos familia", w.LuciaId);
        await QuotaAsync(w, lucia, 1_000);
        await QuotaAsync(w, fotos, 2_000);
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        await FileAsync(w, w.LuciaId, viajes, "a.jpg", 900, 1);
        await FileAsync(w, w.LuciaId, fotos.Root, "ya.bin", 1000, 2);
        await ExecuteAsync(host, $"""UPDATE storage.usage_counters SET "ReservedBytes" = 200 WHERE "ScopeId" = {fotos.Id}""");
        var empty = await FolderAsync(w, lucia.Root, "Vacía");

        var tooBig = await ProblemAsync(await MoveAsync(w, viajes, fotos.Root), HttpStatusCode.InsufficientStorage, "quota_exceeded");

        Assert.Equal(("space", 900L, 800L), (tooBig.GetProperty("scope").GetString(), tooBig.GetProperty("requiredBytes").GetInt64(), tooBig.GetProperty("availableBytes").GetInt64()));
        Assert.Equal((900L, 1000L), (await UsedAsync(w, lucia), await UsedAsync(w, fotos)));
        Assert.Equal(lucia.Id, await SpaceOfAsync(host, viajes));

        await ExecuteAsync(host, $"""UPDATE storage.usage_counters SET "ReservedBytes" = 0 WHERE "ScopeId" = {fotos.Id}""");
        await OkAsync(MoveAsync(w, viajes, fotos.Root));

        Assert.Equal((null, (int?)80), (await WarnedAsync(host, lucia.Id), await WarnedAsync(host, fotos.Id)));
        // storage.md 2.7: the admission also applies to a subtree without bytes once the destination is over its quota.
        await QuotaAsync(w, fotos, 100);
        await ProblemAsync(await MoveAsync(w, empty, fotos.Root), HttpStatusCode.InsufficientStorage, "quota_exceeded");
    }

    internal static Task<int?> WarnedAsync(OidcTestHost host, Guid space) =>
        SqlAsync<int?>(host, $"""SELECT "WarnedThreshold"::int AS "Value" FROM storage.usage_counters WHERE "ScopeId" = {space}""");

    [Fact]
    public async Task A_stricter_destination_needs_confirmation_and_a_name_clash_is_name_conflict()
    {
        await using var host = await StartAsync(fixture);
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var other = await SpaceAsync(w, "Sin versiones", w.LuciaId);
        await OkAsync(SendAsync(host, HttpMethod.Put, $"/api/spaces/{other.Id}/versioning", new { enabled = false, confirm = true }, w.Root));
        await OkAsync(SendAsync(host, HttpMethod.Patch, $"/api/spaces/{other.Id}", new { trashDays = 1 }, w.Root));
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        await FileAsync(w, w.LuciaId, viajes, "a.jpg", 10, 1);
        await FileAsync(w, w.LuciaId, viajes, "a.jpg", 20, 2);
        var trashed = await FileAsync(w, w.LuciaId, viajes, "b.jpg", 30, 3);
        await OkAsync(SendAsync(host, HttpMethod.Delete, $"/api/nodes/{trashed}", null, w.Lucia));
        var clash = await FolderAsync(w, other.Root, "Viajes");

        var ask = await ProblemAsync(await MoveAsync(w, viajes, other.Root), HttpStatusCode.Conflict, "confirmation_required");

        Assert.Equal((1, 1), (ask.GetProperty("affectedVersions").GetInt32(), ask.GetProperty("affectedTrashedNodes").GetInt32()));
        Assert.Equal(lucia.Id, await SpaceOfAsync(host, viajes));
        await ProblemAsync(await MoveAsync(w, viajes, other.Root, confirm: true), HttpStatusCode.Conflict, "name_conflict");
        Assert.Equal(lucia.Id, await SpaceOfAsync(host, viajes));
        var renamed = await SendAsync(host, HttpMethod.Patch, $"/api/nodes/{viajes}", new { parentId = other.Root, name = "Viajes 2", confirm = true }, w.Lucia);
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        Assert.Equal(other.Id, await SpaceOfAsync(host, viajes));
        await AssertTreeAsync(host);
    }

    [Fact]
    public async Task A_DeviceRoot_does_not_cross_Spaces_in_any_shape()
    {
        await using var host = await StartAsync(fixture);
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var other = await SpaceAsync(w, "Fotos", w.LuciaId);
        var holder = await FolderAsync(w, lucia.Root, "Dispositivos");
        var movil = await AddAsync(host, holder, StorageNodeKind.DeviceRoot, "Móvil");
        var inside = await FolderAsync(w, movil, "DCIM");
        var album = await FolderAsync(w, lucia.Root, "Álbum");
        var tablet = await AddAsync(host, other.Root, StorageNodeKind.DeviceRoot, "Tablet");
        var inTablet = await FolderAsync(w, tablet, "Fotos");

        foreach (var (node, parent) in new[] { (movil, other.Root), (inside, other.Root), (holder, other.Root), (album, tablet), (album, inTablet) })
            await ProblemAsync(await MoveAsync(w, node, parent), HttpStatusCode.Conflict, "device_root_cross_space_move");
        await AssertTreeAsync(host);
    }

    [Fact]
    public async Task Purge_in_progress_too_many_Nodes_and_a_Space_being_deleted_are_refused()
    {
        await using var host = await StartAsync(fixture, settings: new() { ["Storage:CrossSpaceMoveMaxNodes"] = "1000" });
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var other = await SpaceAsync(w, "Fotos", w.LuciaId);
        var big = await FolderAsync(w, lucia.Root, "Grande");
        await AddAsync(host, big, StorageNodeKind.Folder, [.. Enumerable.Range(0, 1000).Select(i => $"c{i}")]);
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        var trashed = await FolderAsync(w, viajes, "Vieja");
        await OkAsync(SendAsync(host, HttpMethod.Delete, $"/api/nodes/{trashed}", null, w.Lucia));

        await ProblemAsync(await MoveAsync(w, big, other.Root), HttpStatusCode.Conflict, "move_too_large");
        await ExecuteAsync(host, $"""UPDATE storage.nodes SET "PurgeStartedAt" = now() WHERE "Id" = {trashed}""");
        await ProblemAsync(await MoveAsync(w, viajes, other.Root), HttpStatusCode.Conflict, "purge_in_progress");
        await ExecuteAsync(host, $"""UPDATE storage.nodes SET "PurgeStartedAt" = NULL WHERE "Id" = {trashed}""");
        await ExecuteAsync(host, $"""UPDATE storage.spaces SET "State" = 'Deleting' WHERE "Id" = {other.Id}""");
        await ProblemAsync(await MoveAsync(w, viajes, other.Root), HttpStatusCode.Conflict, "space_deleting");
        Assert.Equal(lucia.Id, await SpaceOfAsync(host, viajes));
    }

    [Fact]
    public async Task Delete_is_needed_only_across_Spaces_and_nothing_is_revealed_about_an_unreadable_destination()
    {
        await using var host = await StartAsync(fixture);
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var other = await SpaceAsync(w, "Fotos", w.LuciaId);
        var secret = await SpaceAsync(w, "Privado", w.PabloId);
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        var archive = await FolderAsync(w, lucia.Root, "Archivo");
        var noDelete = await TokenAsync(host, w.LuciaId, [lucia.Root, other.Root], "read", "write", "move");
        var noWriteThere = await TokenAsync(host, w.LuciaId, [lucia.Root], "read", "write", "move", "delete");
        var onlyMove = await TokenAsync(host, w.LuciaId, [lucia.Root, other.Root], "move");

        await ProblemAsync(await MoveAsync(w, viajes, other.Root, noDelete), HttpStatusCode.Forbidden, "node_action_denied");
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.access.denied" && a.Details.GetProperty("action").GetString() == "delete");
        Assert.Equal(lucia.Id, await SpaceOfAsync(host, viajes));
        Assert.Equal(HttpStatusCode.NoContent, (await MoveAsync(w, viajes, archive, noDelete)).StatusCode);
        await ProblemAsync(await MoveAsync(w, viajes, other.Root, onlyMove), HttpStatusCode.NotFound, "node_not_found");

        var missing = await MoveAsync(w, viajes, Guid.NewGuid());
        var missingBody = await missing.Content.ReadAsStringAsync();
        foreach (var bearer in new[] { w.Lucia, noDelete, noWriteThere })
        {
            var hidden = await MoveAsync(w, viajes, bearer == noWriteThere ? other.Root : secret.Root, bearer);
            Assert.Equal((missing.StatusCode, WithoutTrace(missingBody)), (hidden.StatusCode, WithoutTrace(await hidden.Content.ReadAsStringAsync())));
        }
    }

    internal static string WithoutTrace(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"", "");

    [Fact]
    public async Task An_assigned_admin_moves_only_between_Spaces_of_the_same_owner_even_if_it_changes_after_authorizing()
    {
        var after = new AfterAuthorize();
        await using var host = await StartAsync(fixture, after.Register);
        var w = await WorldAsync(host);
        var trips = await SpaceAsync(w, "Viajes Pablo", w.PabloId);
        var pablo = await SpaceAsync(w, "Pablo", w.PabloId);
        var martas = await SpaceAsync(w, "Marta", w.MartaId);
        foreach (var space in new[] { trips, pablo })
            await OkAsync(SendAsync(host, HttpMethod.Put, $"/api/admin/admins/{w.MartaId}/assignments/spaces/{space.Id}", null, w.Root));
        var folder = await FolderAsync(w, trips.Root, "Roma");

        await ProblemAsync(await MoveAsync(w, folder, martas.Root, w.Marta), HttpStatusCode.Forbidden, "move_requires_superadmin");
        Assert.Contains(await AuditAsync(host), a => a.Action == "storage.access.denied" && a.Outcome == "Denied"
            && a.Details.GetProperty("reason").GetString() == "move_requires_superadmin");

        after.Run("write", pablo.Root, () => OkAsync(SendAsync(host, HttpMethod.Put, $"/api/spaces/{pablo.Id}/owner", new { ownerUserId = w.MartaId }, w.Root)));
        await ProblemAsync(await MoveAsync(w, folder, pablo.Root, w.Marta), HttpStatusCode.Forbidden, "move_requires_superadmin");
        Assert.Equal(trips.Id, await SpaceOfAsync(host, folder));

        await OkAsync(SendAsync(host, HttpMethod.Put, $"/api/spaces/{pablo.Id}/owner", new { ownerUserId = w.PabloId }, w.Root));
        await OkAsync(SendAsync(host, HttpMethod.Put, $"/api/admin/admins/{w.MartaId}/assignments/spaces/{pablo.Id}", null, w.Root));
        await OkAsync(MoveAsync(w, folder, pablo.Root, w.Marta));
        Assert.Equal(pablo.Id, await SpaceOfAsync(host, folder));
        Assert.Contains(await AuditAsync(host), a => a.Action == "authorization.admin.access");
        await CrossSpaceMoveInterleavingTests.AssertConsistentAsync(host);
    }

    /// <summary>Runs something once, right after an authorization of an action on a Node has been answered.</summary>
    internal sealed class AfterAuthorize
    {
        private (string Action, Guid Node, Func<Task> Then)? armed;

        public void Run(string action, Guid node, Func<Task> then) => armed = (action, node, then);

        public void Register(IServiceCollection services)
        {
            var inner = services.Last(s => s.ServiceType == typeof(IAuthorizationService));
            services.Remove(inner);
            services.Add(new ServiceDescriptor(typeof(IAuthorizationService), sp => new Decorator(this, inner.ImplementationFactory is { } factory
                ? (IAuthorizationService)factory(sp)
                : (IAuthorizationService)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)), inner.Lifetime));
        }

        private sealed class Decorator(AfterAuthorize owner, IAuthorizationService inner) : IAuthorizationService
        {
            public async Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
            {
                var decision = await inner.AuthorizeAsync(principal, action, nodeId, ct);
                if (owner.armed is { } armed && armed.Action == action && armed.Node == nodeId)
                {
                    owner.armed = null;
                    await armed.Then();
                }
                return decision;
            }
        }
    }

    private sealed class CommitDuringMove : IStorageLockHook
    {
        public Func<string, string, Task>? OnLock { get; set; }

        public Task AfterLockAsync(string point, string key, CancellationToken ct) => OnLock?.Invoke(point, key) ?? Task.CompletedTask;
    }

    // PM: a writer that locked nodes without the tree lock applies the Space state to the Space the Node is in now.
    [Fact]
    public async Task A_commit_that_waited_for_a_move_is_refused_if_the_new_Space_is_being_deleted()
    {
        var hook = new CommitDuringMove();
        await using var host = await StartAsync(fixture, services => services.AddSingleton<IStorageLockHook>(hook));
        var w = await WorldAsync(host);
        var lucia = await SpaceAsync(w, "Lucía", w.LuciaId);
        var other = await SpaceAsync(w, "Fotos", w.LuciaId);
        var viajes = await FolderAsync(w, lucia.Root, "Viajes");
        Task<CommitVersionResult>? commit = null;
        var deleting = false;
        hook.OnLock = async (point, key) =>
        {
            if (commit is null && point == StorageLockPoints.Subtree)
            {
                using (ExecutionContext.SuppressFlow())
                    commit = Task.Run(() => CommitAsync(host, w.LuciaId, viajes, "a.jpg", 10, 1));
                while (await SqlAsync<int>(host, $"""SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()""") == 0)
                    await Task.Yield();
            }
            else if (commit is not null && !deleting && key.Contains(viajes.ToString("D"), StringComparison.OrdinalIgnoreCase)
                && point is var p && (p == StorageLockPoints.ParentForInsert || p == StorageLockPoints.OrderedNode || p == StorageLockPoints.ForUpdate))
            {
                deleting = true;
                await ExecuteAsync(host, $"""UPDATE storage.spaces SET "State" = 'Deleting' WHERE "Id" = {other.Id}""");
            }
        };

        await OkAsync(MoveAsync(w, viajes, other.Root));
        var outcome = await commit!.ContinueWith(t => t.IsFaulted ? t.Exception!.ToString() : t.Result.ToString(), TaskScheduler.Default);

        Assert.True(deleting);
        Assert.Contains("space_deleting", outcome);
    }
}
