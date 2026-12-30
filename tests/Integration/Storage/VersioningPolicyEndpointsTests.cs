using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Versions;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using SpaceId = DeviceCloud.Storage.Domain.SpaceId;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0059: versioning policy of a Space and overrides per folder, through the real Host and PostgreSQL (ADR-0017, integration layer).
/// Versions are created with <see cref="IStorageIngestion"/> so the count of <c>affectedVersions</c> runs against real rows.
/// </summary>
public sealed class VersioningPolicyEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"versioning_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record World(OidcTestHost Host, string Bearer, Guid Space, Guid Root, Guid User);

    /// <summary>"lucia" owns the shared Space "Lucía" with the default policy (10 Versions, 90 days).</summary>
    private static async Task<World> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new World(host, await LoginAsync(host, "lucia"), body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static CurrentPrincipal AsUser(Guid user) => new(PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>Commits one more Version of <paramref name="name"/> under <paramref name="parent"/>; <paramref name="n"/> orders them (newer source mtime = higher).</summary>
    private static async Task<Guid> CommitAsync(World w, Guid parent, string name, int n)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var content = BitConverter.GetBytes(n).Concat(name.Select(c => (byte)c)).ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        var result = await ingestion.CommitVersionAsync(AsUser(w.User), new CommitVersionRequest(parent, name, hash, content.Length, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(n), null), default);
        return Assert.IsType<CommitVersionResult.Created>(result).NodeId;
    }

    private static Task<HttpResponseMessage> PutOverrideAsync(World w, Guid node, object body, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/versioning", body, bearer ?? w.Bearer);

    private static Task<HttpResponseMessage> PutSpaceAsync(World w, object body, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Put, $"/api/spaces/{w.Space}/versioning", body, bearer ?? w.Bearer);

    private static async Task<JsonElement> GetOverrideAsync(World w, Guid node)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{node}/versioning", null, w.Bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<int> VersionCountAsync(World w, Guid file) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{file}/versions", null, w.Bearer))).GetArrayLength();

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static async Task<int> DeniedAttemptsAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.access.denied" && e.Outcome == "Denied").SumAsync(e => e.RepeatCount);
    }

    private static async Task<string> TokenAsync(OidcTestHost host, Guid user, Guid scopeNode, params string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new IdentityUserId(user), TokenKind.ApiKey, "limitado", generated.Prefix, generated.Hash,
                DeviceCloud.Identity.Domain.TokenScope.Create([scopeNode], actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    // Escenario: override en una carpeta
    [Fact]
    public async Task A_stricter_override_with_confirm_is_204_and_the_subfolder_inherits_it()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var year = await FolderAsync(w, fotos, "2026");

        var put = await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true });

        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        var inherited = await GetOverrideAsync(w, year);
        Assert.Equal(JsonValueKind.Null, inherited.GetProperty("override").ValueKind);
        Assert.Equal((true, 3, 30), (inherited.GetProperty("effective").GetProperty("enabled").GetBoolean(), inherited.GetProperty("effective").GetProperty("maxVersions").GetInt32(),
            inherited.GetProperty("effective").GetProperty("maxAgeDays").GetInt32()));
        Assert.Equal(fotos, inherited.GetProperty("inheritedFromNodeId").GetGuid());
        var own = await GetOverrideAsync(w, fotos);
        Assert.Equal(3, own.GetProperty("override").GetProperty("maxVersions").GetInt32());
        Assert.Equal(fotos, own.GetProperty("inheritedFromNodeId").GetGuid());
        var node = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{year}", null, w.Bearer));
        Assert.Equal(3, node.GetProperty("effectiveVersioning").GetProperty("maxVersions").GetInt32());
        Assert.Equal(fotos, node.GetProperty("inheritedFromNodeId").GetGuid());
        Assert.Contains(("storage.versioning_override.set", "Succeeded"), await AuditAsync(host));
    }

    [Fact]
    public async Task Without_an_override_the_folder_inherits_the_Space_and_has_no_origin_node()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");

        var view = await GetOverrideAsync(w, fotos);

        Assert.Equal(JsonValueKind.Null, view.GetProperty("override").ValueKind);
        Assert.Equal(10, view.GetProperty("effective").GetProperty("maxVersions").GetInt32());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("inheritedFromNodeId").ValueKind);
    }

    // Escenario: endurecer sin confirmación
    [Fact]
    public async Task A_stricter_override_without_confirm_is_409_with_the_versions_the_new_policy_would_purge_and_changes_nothing()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        Guid doc = default;
        for (var i = 0; i < 9; i++) // the current one and 8 non-current
            doc = await CommitAsync(w, fotos, "doc.txt", i);

        var refused = await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30 });
        var body = await JsonAsync(refused);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(("confirmation_required", 5), (body.GetProperty("code").GetString(), body.GetProperty("affectedVersions").GetInt32()));
        Assert.Equal(JsonValueKind.Null, (await GetOverrideAsync(w, fotos)).GetProperty("override").ValueKind);
        Assert.DoesNotContain(("storage.versioning_override.set", "Succeeded"), await AuditAsync(host));
        Assert.Equal(9, await VersionCountAsync(w, doc)); // setting a policy never purges: that is the retention pass (0060)

        var confirmed = await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true });
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(9, await VersionCountAsync(w, doc));
    }

    [Fact]
    public async Task A_File_protected_by_a_nested_override_is_not_counted()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var privado = await FolderAsync(w, fotos, "Privado");
        for (var i = 0; i < 9; i++)
        {
            await CommitAsync(w, fotos, "a.txt", i);
            await CommitAsync(w, privado, "b.txt", i);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await PutOverrideAsync(w, privado, new { enabled = true, maxVersions = 50, maxAgeDays = (int?)null })).StatusCode);

        var refused = await JsonAsync(await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30 }));

        Assert.Equal(5, refused.GetProperty("affectedVersions").GetInt32()); // only a.txt: b.txt keeps its own 50
    }

    // Escenario: desactivar el versionado del Espacio
    [Fact]
    public async Task Disabling_the_Space_versioning_needs_confirm_is_audited_and_new_Versions_replace_the_current_one()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        Guid doc = default;
        for (var i = 0; i < 4; i++) // 3 non-current
            doc = await CommitAsync(w, w.Root, "doc.txt", i);

        var refused = await PutSpaceAsync(w, new { enabled = false });
        var body = await JsonAsync(refused);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(("confirmation_required", 3), (body.GetProperty("code").GetString(), body.GetProperty("affectedVersions").GetInt32()));
        Assert.True((await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer))).GetProperty("versioning").GetProperty("enabled").GetBoolean());

        var confirmed = await PutSpaceAsync(w, new { enabled = false, confirm = true });

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer));
        Assert.False(space.GetProperty("versioning").GetProperty("enabled").GetBoolean());
        Assert.Contains(("storage.space.versioning_changed", "Succeeded"), await AuditAsync(host));
        var before = await VersionCountAsync(w, doc);
        await CommitAsync(w, w.Root, "doc.txt", 10);
        Assert.Equal(before, await VersionCountAsync(w, doc)); // the new Version took the place of the current one
    }

    [Fact]
    public async Task A_looser_Space_policy_is_204_and_the_same_policy_again_is_not_audited_twice()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);

        Assert.Equal(HttpStatusCode.NoContent, (await PutSpaceAsync(w, new { enabled = true, maxVersions = 100, maxAgeDays = 365 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutSpaceAsync(w, new { enabled = true, maxVersions = 100, maxAgeDays = 365 })).StatusCode);

        Assert.Single(await AuditAsync(host), a => a.Action == "storage.space.versioning_changed");
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer));
        Assert.Equal(100, space.GetProperty("versioning").GetProperty("maxVersions").GetInt32());
    }

    // Escenario: quitar el override
    [Fact]
    public async Task Removing_the_override_makes_the_folder_inherit_the_Space_again()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        Assert.Equal(HttpStatusCode.NoContent, (await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true })).StatusCode);

        var removed = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning", null, w.Bearer);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode); // looser than 3/30: no confirmation and no body
        var view = await GetOverrideAsync(w, fotos);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("override").ValueKind);
        Assert.Equal(10, view.GetProperty("effective").GetProperty("maxVersions").GetInt32());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("inheritedFromNodeId").ValueKind);
        Assert.Contains(("storage.versioning_override.removed", "Succeeded"), await AuditAsync(host));
    }

    [Fact]
    public async Task Removing_an_override_that_keeps_more_history_than_the_Space_needs_confirm_in_the_body()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        for (var i = 0; i < 9; i++)
            await CommitAsync(w, fotos, "doc.txt", i);
        Assert.Equal(HttpStatusCode.NoContent, (await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 50, maxAgeDays = (int?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutSpaceAsync(w, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true })).StatusCode);

        var refused = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning", null, w.Bearer);
        var body = await JsonAsync(refused);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(5, body.GetProperty("affectedVersions").GetInt32());
        Assert.Equal(50, (await GetOverrideAsync(w, fotos)).GetProperty("override").GetProperty("maxVersions").GetInt32());

        var confirmed = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning", new { confirm = true }, w.Bearer);

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetOverrideAsync(w, fotos)).GetProperty("override").ValueKind);
    }

    // Escenario: override en un fichero
    [Fact]
    public async Task An_override_on_a_File_is_400_not_a_folder()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var doc = await CommitAsync(w, w.Root, "doc.txt", 1);

        var put = await PutOverrideAsync(w, doc, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true });
        var get = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{doc}/versioning", null, w.Bearer);
        var delete = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{doc}/versioning", null, w.Bearer);

        Assert.All([put, get, delete], r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal("not_a_folder", await CodeAsync(put));
    }

    // Escenario: política inválida
    [Theory]
    [InlineData(0, 30)]
    [InlineData(3, 0)]
    [InlineData(1001, 30)]
    public async Task A_policy_out_of_range_is_400_invalid_policy(int versions, int days)
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");

        var node = await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = versions, maxAgeDays = days, confirm = true });
        var space = await PutSpaceAsync(w, new { enabled = true, maxVersions = versions, maxAgeDays = days, confirm = true });

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_policy"), (node.StatusCode, await CodeAsync(node)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_policy"), (space.StatusCode, await CodeAsync(space)));
    }

    [Fact]
    public async Task A_body_without_enabled_is_400_invalid_policy()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");

        var response = await PutOverrideAsync(w, fotos, new { maxVersions = 3 });

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_policy"), (response.StatusCode, await CodeAsync(response)));
    }

    [Fact]
    public async Task Unknown_Nodes_and_Spaces_are_404()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);

        var node = await PutOverrideAsync(w, Guid.NewGuid(), new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true });
        var space = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{Guid.NewGuid()}/versioning", new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true }, w.Bearer);

        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (node.StatusCode, await CodeAsync(node)));
        Assert.Equal((HttpStatusCode.NotFound, "space_not_found"), (space.StatusCode, await CodeAsync(space)));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_Token_without_admin_is_403_node_action_denied_and_audited()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var limited = await TokenAsync(host, w.User, w.Root, "read", "write");

        var node = await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true }, limited);
        var space = await PutSpaceAsync(w, new { enabled = false, confirm = true }, limited);
        var delete = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning", null, limited);
        var read = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{fotos}/versioning", null, limited);

        Assert.All([node, space, delete], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal("node_action_denied", await CodeAsync(node));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode); // 'read' is enough to look
        Assert.Equal(3, await DeniedAttemptsAsync(host)); // aggregated by principal and Node (issue 0089): the sum of the repeats is the number of denials
        Assert.Equal(JsonValueKind.Null, (await GetOverrideAsync(w, fotos)).GetProperty("override").ValueKind);
        Assert.True((await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer))).GetProperty("versioning").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Concurrent_changes_of_the_Space_policy_never_fail_with_a_server_error()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            PutSpaceAsync(w, new { enabled = true, maxVersions = 100 + i, maxAgeDays = 365, confirm = true })));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Conflict, $"unexpected {r.StatusCode}"));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer));
        Assert.InRange(space.GetProperty("versioning").GetProperty("maxVersions").GetInt32(), 100, 105);
    }

    /// <summary>
    /// Review of 0059, finding 1: a Space read before the transaction stays tracked, and the read under the lock must not return that stale copy.
    /// Writer B has already read the Space at 10/90 when writer A commits 100/365: B asking for 10/90 is now stricter, not "no change".
    /// </summary>
    [Fact]
    public async Task A_Space_read_before_the_lock_does_not_hide_a_change_committed_in_between()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        await using var scopeB = host.Factory.Services.CreateAsyncScope();
        var spacesB = scopeB.ServiceProvider.GetRequiredService<ISpaceRepository>();
        Assert.Equal(10, (await spacesB.GetAsync(new SpaceId(w.Space), default))!.Versioning.MaxVersions); // B reads: tracked at 10/90
        Assert.Equal(HttpStatusCode.NoContent, (await PutSpaceAsync(w, new { enabled = true, maxVersions = 100, maxAgeDays = 365, confirm = true })).StatusCode); // A commits

        var thrown = await Assert.ThrowsAsync<NodeException>(() => scopeB.ServiceProvider.GetRequiredService<VersioningPolicies>().SetSpaceAsync(
            AsUser(w.User), w.Space, new SetVersioningCommand(true, 10, 90), null, default));

        Assert.Equal("confirmation_required", thrown.Code);
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}", null, w.Bearer));
        Assert.Equal(100, space.GetProperty("versioning").GetProperty("maxVersions").GetInt32());
    }

    [Fact]
    public async Task Delete_takes_confirm_from_the_query_string()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        for (var i = 0; i < 9; i++)
            await CommitAsync(w, fotos, "doc.txt", i);
        Assert.Equal(HttpStatusCode.NoContent, (await PutOverrideAsync(w, fotos, new { enabled = true, maxVersions = 50, maxAgeDays = (int?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutSpaceAsync(w, new { enabled = true, maxVersions = 3, maxAgeDays = 30, confirm = true })).StatusCode);

        var refused = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning?confirm=false", null, w.Bearer);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var confirmed = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{fotos}/versioning?confirm=true", null, w.Bearer);

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetOverrideAsync(w, fotos)).GetProperty("override").ValueKind);
    }

    [Fact]
    public async Task A_body_without_enabled_is_404_on_a_missing_Node_and_403_audited_without_admin()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var limited = await TokenAsync(host, w.User, w.Root, "read", "write");

        var missing = await PutOverrideAsync(w, Guid.NewGuid(), new { maxVersions = 3 });
        var denied = await PutOverrideAsync(w, fotos, new { maxVersions = 3 }, limited);

        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (missing.StatusCode, await CodeAsync(missing)));
        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (denied.StatusCode, await CodeAsync(denied)));
        Assert.Contains(("storage.access.denied", "Denied"), await AuditAsync(host));
    }
}
