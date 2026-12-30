using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>
/// Issue 0090: <c>GET /api/admin/audit</c> over HTTP with real PostgreSQL and the real Host (ADR-0017, integration layer). Users, Spaces,
/// assignments and entries are real rows; each test has its own database.
/// </summary>
public sealed class AuditQueryHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Path = "/api/admin/audit";

    private sealed class Rig(OidcTestHost host, string connectionString) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string ConnectionString { get; } = connectionString;

        public HttpClient Client(string bearer)
        {
            var client = Host.SecureClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            return client;
        }

        public async Task<(Guid Id, string Bearer)> UserAsync(string role)
        {
            var id = Guid.NewGuid();
            return (id, await Host.MintAsync("pwa", id, role: role));
        }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public async Task ExecAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        public async Task<Guid> SpaceAsync(Guid owner, string name)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            return space.Id.Value;
        }

        /// <summary>Seeds one entry the way the log would have written it.</summary>
        public async Task<Guid> EntryAsync(
            string action, DateTimeOffset at, string principalType = "User", Guid? principalId = null, Guid? principalUserId = null, Guid? spaceId = null,
            Guid? targetId = null, Guid? nodeId = null, string outcome = "Succeeded", int repeat = 1, DateTimeOffset? lastAt = null)
        {
            var id = Guid.NewGuid();
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            db.Entries.Add(new AuditEntry(id, at, principalType, principalId, action, nodeId, "{}", outcome, targetId, "10.0.0.1", spaceId, principalUserId, null, null, repeat, lastAt ?? at));
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<List<AuditEntry>> AuditAsync(string action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        }

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync()
    {
        var database = $"auditq_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        return new Rig(host, connectionString);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    private static async Task<JsonElement> QueryAsync(HttpClient client, string query = "")
    {
        var response = await client.GetAsync(Path + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static List<Guid> Ids(JsonElement body) => body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static string AssignSpace(Guid admin, Guid space) => $"/api/admin/admins/{admin}/assignments/spaces/{space}";

    private static string AssignUser(Guid admin, Guid user) => $"/api/admin/admins/{admin}/assignments/users/{user}";

    // PostgreSQL keeps microseconds: a base with sub-microsecond ticks would not round-trip.
    private static readonly DateTimeOffset Base = new(DateTimeOffset.UtcNow.AddHours(-5).UtcTicks / 10 * 10, TimeSpan.Zero);

    // Escenario: el superadmin consulta storage.* y recibe todo Storage, lo más nuevo primero, con repeatCount y lastAt
    [Fact]
    public async Task The_superadmin_queries_a_prefix_and_gets_every_entry_of_it_newest_first_with_repeatCount_and_lastAt()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        var first = await rig.EntryAsync("storage.node.created", Base.AddMinutes(1), spaceId: space);
        var aggregated = await rig.EntryAsync("storage.access.denied", Base.AddMinutes(2), outcome: "Denied", repeat: 5, lastAt: Base.AddMinutes(40), spaceId: space);
        var last = await rig.EntryAsync("storage.file.uploaded", Base.AddMinutes(3), spaceId: space);
        await rig.EntryAsync("identity.login.failed", Base.AddMinutes(4), principalType: "Anonymous", outcome: "Failed");

        var body = await QueryAsync(rig.Client(rootBearer), "?action=storage.*");

        Assert.Equal([last, aggregated, first], Ids(body));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(5, items[1].GetProperty("repeatCount").GetInt32());
        Assert.Equal(Base.AddMinutes(40), items[1].GetProperty("lastAt").GetDateTimeOffset());
        Assert.Equal(Base.AddMinutes(2), items[1].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("storage.access.denied", items[1].GetProperty("action").GetString());
        Assert.Equal("Denied", items[1].GetProperty("outcome").GetString());
        Assert.Equal(space, items[1].GetProperty("spaceId").GetGuid());
        Assert.Equal("10.0.0.1", items[1].GetProperty("sourceAddress").GetString());
        Assert.Equal("User", items[1].GetProperty("principal").GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Object, items[1].GetProperty("details").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("nextCursor").ValueKind);
    }

    // Escenario: un admin solo ve las entradas de los Espacios de su ámbito; no puede enumerar ni filtrar lo ajeno
    [Fact]
    public async Task An_admin_sees_the_entries_of_its_Spaces_and_cannot_enumerate_or_filter_the_rest()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, martaBearer) = await rig.UserAsync("admin");
        var (outsider, _) = await rig.UserAsync("user");
        var lucia = await rig.SpaceAsync(Guid.NewGuid(), "Lucía");
        var viajes = await rig.SpaceAsync(Guid.NewGuid(), "Viajes");
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AssignSpace(marta, lucia), null)).StatusCode);
        var nodeInLucia = Guid.NewGuid();
        var nodeInViajes = Guid.NewGuid();
        var targetInViajes = Guid.NewGuid();
        var mine = await rig.EntryAsync("storage.node.created", Base.AddMinutes(1), spaceId: lucia, nodeId: nodeInLucia, principalId: Guid.NewGuid());
        var hiddenInViajes = await rig.EntryAsync("storage.node.created", Base.AddMinutes(2), spaceId: viajes, nodeId: nodeInViajes, targetId: targetInViajes, principalId: outsider, principalUserId: outsider);
        var hiddenLogin = await rig.EntryAsync("identity.login.succeeded", Base.AddMinutes(3), principalId: outsider, principalUserId: outsider);
        var client = rig.Client(martaBearer);

        Assert.Equal([mine], Ids(await QueryAsync(client, "?action=storage.node.created")));
        // Unfiltered, the admin also sees the audit of its own assignment (it names Lucía's Space), and still nothing of the rest.
        var unfiltered = Ids(await QueryAsync(client));
        Assert.Contains(mine, unfiltered);
        Assert.DoesNotContain(hiddenInViajes, unfiltered);
        Assert.DoesNotContain(hiddenLogin, unfiltered);
        // Filtering by something out of scope reveals nothing: the answer is empty, as if it did not exist.
        Assert.Empty(Ids(await QueryAsync(client, $"?spaceId={viajes}")));
        Assert.Empty(Ids(await QueryAsync(client, $"?nodeId={nodeInViajes}")));
        Assert.Empty(Ids(await QueryAsync(client, $"?targetId={targetInViajes}")));
        Assert.Empty(Ids(await QueryAsync(client, $"?principalId={outsider}")));
        Assert.Empty(Ids(await QueryAsync(client, $"?principalId={outsider}&principalType=User")));
        Assert.Empty(Ids(await QueryAsync(client, $"?targetCreatedBy={outsider}")));
        Assert.Equal([mine], Ids(await QueryAsync(client, $"?spaceId={lucia}")));
        // The superadmin does see all of it.
        var all = Ids(await QueryAsync(rig.Client(rootBearer)));
        Assert.Contains(mine, all);
        Assert.Contains(hiddenInViajes, all);
        Assert.Contains(hiddenLogin, all);
    }

    // Escenario: el login fallido de un usuario asignado aparece al filtrar por su principalId
    [Fact]
    public async Task The_failed_login_of_an_assigned_user_appears_when_the_admin_filters_by_that_user()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, martaBearer) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var (ana, _) = await rig.UserAsync("user");
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AssignUser(marta, pablo), null)).StatusCode);
        // identity.login.failed is recorded by an anonymous principal: the user it names is the target.
        var failed = await rig.EntryAsync("identity.login.failed", Base.AddMinutes(1), principalType: "Anonymous", outcome: "Failed", targetId: pablo);
        await rig.EntryAsync("identity.login.failed", Base.AddMinutes(2), principalType: "Anonymous", outcome: "Failed", targetId: ana);
        // An entry of a user the admin may see by being its principal, found by the same filter.
        var own = await rig.EntryAsync("identity.login.succeeded", Base.AddMinutes(3), principalId: pablo, principalUserId: pablo);
        var client = rig.Client(martaBearer);

        Assert.Equal([own, failed], Ids(await QueryAsync(client, $"?principalId={pablo}")));
        Assert.Equal([failed], Ids(await QueryAsync(client, $"?principalId={pablo}&action=identity.login.failed")));
        Assert.Empty(Ids(await QueryAsync(client, $"?principalId={ana}")));
    }

    // Escenario (Q53): el Espacio personal de un usuario asignado es visible mientras la asignación exista
    [Fact]
    public async Task The_entries_of_the_personal_Space_of_an_assigned_user_are_visible_until_the_assignment_is_removed()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, martaBearer) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var personal = await rig.SpaceAsync(pablo, "Pablo");
        var entry = await rig.EntryAsync("storage.node.created", Base.AddMinutes(1), spaceId: personal, principalId: Guid.NewGuid());
        var root = rig.Client(rootBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await root.PutAsync(AssignUser(marta, pablo), null)).StatusCode);
        var client = rig.Client(martaBearer);

        Assert.Equal([entry], Ids(await QueryAsync(client, $"?spaceId={personal}")));

        Assert.Equal(HttpStatusCode.NoContent, (await root.DeleteAsync(AssignUser(marta, pablo))).StatusCode);

        Assert.Empty(Ids(await QueryAsync(client, $"?spaceId={personal}")));
        Assert.DoesNotContain(entry, Ids(await QueryAsync(client)));
        Assert.Empty(Ids(await QueryAsync(client, "?action=storage.*")));
    }

    // Escenario (Q62): targetCreatedBy limita a los destinos creados por el admin
    [Fact]
    public async Task TargetCreatedBy_returns_the_resets_of_the_users_the_admin_created_and_not_the_others()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, martaBearer) = await rig.UserAsync("admin");
        var root = rig.Client(rootBearer);
        var martaClient = rig.Client(martaBearer);

        var titereResponse = await martaClient.PostAsJsonAsync("/api/admin/users", new { userName = "titere", displayName = "Titere", role = "user" });
        Assert.Equal(HttpStatusCode.Created, titereResponse.StatusCode);
        var titere = Guid.Parse(titereResponse.Headers.Location!.ToString().Split('/')[^1]);
        var pabloResponse = await root.PostAsJsonAsync("/api/admin/users", new { userName = "pablo", displayName = "Pablo", role = "user" });
        Assert.Equal(HttpStatusCode.Created, pabloResponse.StatusCode);
        var pablo = Guid.Parse(pabloResponse.Headers.Location!.ToString().Split('/')[^1]);
        Assert.Equal(HttpStatusCode.NoContent, (await root.PutAsync(AssignUser(marta, pablo), null)).StatusCode);
        // A reset needs an active user; the invitation flow itself is covered elsewhere.
        await rig.ExecAsync($"UPDATE identity.users SET \"Status\" = 'Active' WHERE \"Id\" IN ('{titere}', '{pablo}')");
        foreach (var target in new[] { titere, pablo })
        {
            var reset = await martaClient.PostAsync($"/api/admin/users/{target}/password-reset", null);
            Assert.True(reset.IsSuccessStatusCode, await reset.Content.ReadAsStringAsync());
        }

        var body = await QueryAsync(root, $"?principalId={marta}&targetCreatedBy={marta}&action=identity.password.reset_issued");

        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(titere, item.GetProperty("targetId").GetGuid());
        Assert.Equal(marta, item.GetProperty("principal").GetProperty("id").GetGuid());
        // Without targetCreatedBy both resets are there.
        Assert.Equal(2, Ids(await QueryAsync(root, $"?principalId={marta}&action=identity.password.reset_issued")).Count);
        // An admin that created nobody gets nothing, and a creator that does not exist gives an empty page, not an error.
        Assert.Empty(Ids(await QueryAsync(root, $"?targetCreatedBy={Guid.NewGuid()}")));
    }

    // Escenario: el rol user recibe 403 y la denegación queda auditada
    [Fact]
    public async Task A_user_role_gets_403_insufficient_role_and_the_denial_is_audited()
    {
        await using var rig = await StartAsync();
        var (user, userBearer) = await rig.UserAsync("user");

        var response = await rig.Client(userBearer).GetAsync(Path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(response));
        var denied = Assert.Single(await rig.AuditAsync("authorization.access.denied"));
        Assert.Equal(user, denied.PrincipalId);
        Assert.Equal("Denied", Details(denied).GetProperty("outcome").GetString());
        Assert.Equal("audit.query", Details(denied).GetProperty("data").GetProperty("operation").GetString());
    }

    // Escenario: un rango mayor que Audit:QueryMaxRangeDays es 400 invalid_audit_query
    [Fact]
    public async Task A_range_longer_than_the_maximum_is_400_invalid_audit_query()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var now = DateTimeOffset.UtcNow;

        var tooLong = await rig.Client(rootBearer).GetAsync($"{Path}?from={Uri.EscapeDataString(now.AddDays(-500).ToString("O"))}&to={Uri.EscapeDataString(now.ToString("O"))}");
        var fine = await rig.Client(rootBearer).GetAsync($"{Path}?from={Uri.EscapeDataString(now.AddDays(-300).ToString("O"))}");

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("invalid_audit_query", await CodeAsync(tooLong));
        Assert.Equal(HttpStatusCode.OK, fine.StatusCode);
    }

    // Issue 0267: ?approvalId= returns the entries of that approval only
    [Fact]
    public async Task The_superadmin_filters_by_approvalId()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var approval = Guid.NewGuid();
        var mine = await rig.EntryAsync("mcp.tool.called", Base.AddMinutes(1));
        var other = await rig.EntryAsync("mcp.tool.called", Base.AddMinutes(2));
        await rig.ExecAsync($$$"""UPDATE audit.audit_entries SET "Details" = '{"data":{"approvalId":"{{{approval}}}"}}' WHERE "Id" = '{{{mine}}}'""");
        await rig.ExecAsync($$$"""UPDATE audit.audit_entries SET "Details" = '{"data":{"approvalId":"{{{Guid.NewGuid()}}}"}}' WHERE "Id" = '{{{other}}}'""");

        var body = await QueryAsync(rig.Client(rootBearer), $"?approvalId={approval.ToString().ToUpperInvariant()}");

        Assert.Equal([mine], Ids(body));
    }

    // Parámetros mal formados
    [Theory]
    [InlineData("?outcome=maybe")]
    [InlineData("?principalType=robot")]
    [InlineData("?spaceId=not-a-guid")]
    [InlineData("?approvalId=not-a-guid")]
    [InlineData("?limit=0")]
    [InlineData("?limit=abc")]
    [InlineData("?from=yesterday")]
    [InlineData("?action=sto*rage")]
    public async Task A_malformed_parameter_is_400_invalid_audit_query(string query)
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");

        var response = await rig.Client(rootBearer).GetAsync(Path + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_audit_query", await CodeAsync(response));
    }

    [Fact]
    public async Task A_cursor_that_is_not_ours_is_400_invalid_cursor()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");

        var response = await rig.Client(rootBearer).GetAsync($"{Path}?cursor=garbage");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_cursor", await CodeAsync(response));
    }

    // Escenario: un Token del superadmin no consulta la auditoría
    [Fact]
    public async Task A_Token_of_the_superadmin_is_denied_with_403_interactive_session_required()
    {
        await using var rig = await StartAsync();
        var (root, _) = await rig.UserAsync("superadmin");
        string secret;
        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(DeviceCloud.Identity.Domain.TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                DeviceCloud.Identity.Domain.Token.Issue(DeviceCloud.Identity.Domain.TokenId.New(), new DeviceCloud.Identity.Domain.UserId(root),
                    DeviceCloud.Identity.Domain.TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                    DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            secret = generated.Secret;
        }

        var response = await rig.Client(secret).GetAsync(Path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("interactive_session_required", await CodeAsync(response));
    }

    // ADR-0017: paginación estable aunque una entrada agregada mueva LastAt y RepeatCount entre páginas
    [Fact]
    public async Task Pagination_is_stable_when_aggregated_entries_change_LastAt_between_pages()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var expected = new List<Guid>();
        for (var i = 0; i < 7; i++)
            expected.Add(await rig.EntryAsync("storage.access.denied", Base.AddMinutes(i), outcome: "Denied", targetId: Guid.NewGuid()));
        expected.Reverse();
        var client = rig.Client(rootBearer);

        var page1 = await QueryAsync(client, "?limit=3");
        Assert.Equal(expected.Take(3), Ids(page1));
        // One entry already delivered and one still to come get another repetition: LastAt jumps, At does not.
        Assert.Equal(2, await rig.ScalarAsync<long>(
            $"WITH u AS (UPDATE audit.audit_entries SET \"RepeatCount\" = \"RepeatCount\" + 4, \"LastAt\" = now() WHERE \"Id\" IN ('{expected[0]}', '{expected[4]}') RETURNING 1) SELECT count(*) FROM u"));
        var cursor1 = page1.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor1));

        var page2 = await QueryAsync(client, $"?limit=3&cursor={Uri.EscapeDataString(cursor1!)}");
        Assert.Equal(expected.Skip(3).Take(3), Ids(page2));
        var moved = page2.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetGuid() == expected[4]);
        Assert.Equal(5, moved.GetProperty("repeatCount").GetInt32());
        var cursor2 = page2.GetProperty("nextCursor").GetString();

        var page3 = await QueryAsync(client, $"?limit=3&cursor={Uri.EscapeDataString(cursor2!)}");
        Assert.Equal(expected.Skip(6), Ids(page3));
        Assert.Equal(JsonValueKind.Null, page3.GetProperty("nextCursor").ValueKind);
    }

    // ADR-0017: plan con un millón de entradas, sin Seq Scan, con el SQL exacto que envía el adaptador
    [Fact]
    public async Task The_statements_of_the_query_use_the_indexes_with_a_million_entries()
    {
        await using var rig = await StartAsync();
        await rig.ExecAsync(@"INSERT INTO audit.audit_entries (""Id"", ""At"", ""PrincipalType"", ""PrincipalId"", ""Action"", ""NodeId"", ""Details"", ""Outcome"", ""TargetId"", ""SourceAddress"", ""SpaceId"", ""PrincipalUserId"", ""AggregationKey"", ""WindowStart"", ""RepeatCount"", ""LastAt"")
            SELECT gen_random_uuid(), now() - (g || ' seconds')::interval, 'User', md5('u' || (g % 2000))::uuid,
                   (ARRAY['storage.node.created', 'identity.login.failed', 'storage.file.uploaded'])[1 + g % 3], md5('n' || (g % 20000))::uuid, '{}'::jsonb,
                   (ARRAY['Succeeded', 'Denied'])[1 + g % 2], md5('t' || (g % 5000))::uuid, '10.0.0.1', md5('s' || (g % 1000))::uuid, md5('u' || (g % 2000))::uuid,
                   NULL, NULL, 1, now() - (g || ' seconds')::interval
            FROM generate_series(1, 1000000) AS g");
        await rig.ExecAsync("ANALYZE audit.audit_entries");
        var spaces = new List<Guid>();
        var users = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            spaces.Add(Guid.Parse(await rig.ScalarAsync<string>($"SELECT md5('s' || {i})::uuid::text")));
            users.Add(Guid.Parse(await rig.ScalarAsync<string>($"SELECT md5('u' || {i})::uuid::text")));
        }
        var target = Guid.Parse(await rig.ScalarAsync<string>("SELECT md5('t' || 7)::uuid::text"));
        var cursor = new AuditCursor(DateTimeOffset.UtcNow.AddMinutes(-30), Guid.NewGuid());
        var scoped = new AuditVisibility(false, spaces, users);

        AuditFilter Filter(string? action = null, bool prefix = false, Guid? principal = null, Guid? space = null, Guid? targetId = null, DateTimeOffset? from = null, string? outcome = null) =>
            new(from, null, action, prefix, null, principal, null, space, targetId, outcome);

        var shapes = new Dictionary<string, AuditQuery>
        {
            ["superadmin, no filter"] = new(Filter(), null, AuditVisibility.All, null, 101),
            ["superadmin, cursor"] = new(Filter(), null, AuditVisibility.All, cursor, 101),
            ["superadmin, prefix"] = new(Filter("storage.", true), null, AuditVisibility.All, null, 101),
            ["superadmin, exact action"] = new(Filter("identity.login.failed"), null, AuditVisibility.All, null, 101),
            ["superadmin, space"] = new(Filter(space: spaces[0]), null, AuditVisibility.All, null, 101),
            ["superadmin, target"] = new(Filter(targetId: target), null, AuditVisibility.All, null, 101),
            ["superadmin, principal"] = new(Filter(principal: users[0]), null, AuditVisibility.All, null, 101),
            ["superadmin, range"] = new(Filter(from: DateTimeOffset.UtcNow.AddHours(-1)), null, AuditVisibility.All, null, 101),
            ["superadmin, targetCreatedBy"] = new(Filter(), [target, Guid.NewGuid()], AuditVisibility.All, null, 101),
            ["admin, no filter"] = new(Filter(), null, scoped, null, 101),
            ["admin, prefix and cursor"] = new(Filter("storage.", true), null, scoped, cursor, 101),
            ["admin, space in scope"] = new(Filter(space: spaces[1]), null, scoped, null, 101),
            ["admin, principal"] = new(Filter(principal: users[1]), null, scoped, null, 101),
            ["admin, outcome"] = new(Filter(outcome: "Denied"), null, scoped, null, 101),
        };

        await using var connection = new NpgsqlConnection(rig.ConnectionString);
        await connection.OpenAsync();
        shapes["superadmin, approvalId"] = new(Filter() with { ApprovalId = target }, null, AuditVisibility.All, null, 101);

        var failures = new List<string>();
        foreach (var (name, query) in shapes)
        {
            var (sql, parameters) = EfAuditQueries.BuildSql(query);
            await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql, connection);
            foreach (var p in parameters)
                command.Parameters.Add(p);
            var plan = (string)(await command.ExecuteScalarAsync())!;
            var (seqScan, indexed) = Read(plan);
            if (query.Filter.ApprovalId is not null && !plan.Contains("IX_audit_entries_ApprovalId", StringComparison.Ordinal))
                failures.Add($"{name}: the index of approvalId is not used\n{plan}");
            if (seqScan || !indexed)
                failures.Add($"{name}: seqScan={seqScan}, indexScanOnEntries={indexed}\n{sql}\n{plan}");
        }

        Assert.True(failures.Count == 0, string.Join("\n----\n", failures));
    }

    private static (bool SeqScan, bool Indexed) Read(string plan)
    {
        var seq = false;
        var indexed = false;
        void Walk(JsonElement node)
        {
            if (node.TryGetProperty("Node Type", out var type) && node.TryGetProperty("Relation Name", out var rel) && rel.GetString() == "audit_entries")
            {
                if (type.GetString() == "Seq Scan")
                    seq = true;
                else
                    indexed = true;
            }
            if (node.TryGetProperty("Plans", out var children))
                foreach (var child in children.EnumerateArray())
                    Walk(child);
        }
        using var doc = JsonDocument.Parse(plan);
        foreach (var root in doc.RootElement.EnumerateArray())
            Walk(root.GetProperty("Plan"));
        return (seq, indexed);
    }
}
