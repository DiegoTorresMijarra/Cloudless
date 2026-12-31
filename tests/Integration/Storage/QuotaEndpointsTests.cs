using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using UserId = DeviceCloud.Storage.Domain.UserId;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using GlobalRole = DeviceCloud.Identity.Contracts.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0056: the user usage and quota endpoints with the real Host, PostgreSQL and the principals of E1 (ADR-0017, integration layer).</summary>
public sealed class QuotaEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private string _connectionString = "";

    private async Task ReserveAsync(string scopeType, Guid scopeId, long bytes)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "INSERT INTO storage.usage_counters (\"ScopeType\", \"ScopeId\", \"UsedBytes\", \"ReservedBytes\") VALUES (@t, @i, 0, @b) " +
            "ON CONFLICT (\"ScopeType\", \"ScopeId\") DO UPDATE SET \"ReservedBytes\" = @b", connection);
        command.Parameters.AddWithValue("t", scopeType);
        command.Parameters.AddWithValue("i", scopeId);
        command.Parameters.AddWithValue("b", bytes);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"quotas_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        _connectionString = fixture.ConnectionStringFor(database);
        return await OidcTestHost.StartAsync(_connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: null);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, string Details);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync())
            .Select(e =>
            {
                var json = JsonDocument.Parse(e.DetailsJson).RootElement;
                return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!, json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.DetailsJson);
            }).ToList();
    }

    private static async Task<long?> QuotaOfAsync(OidcTestHost host, Guid user)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserQuotaRepository>().GetAsync(new UserId(user), default))?.QuotaBytes;
    }

    private static async Task AddUsageAsync(OidcTestHost host, Guid user, long bytes)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var unit = scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>();
        var counters = scope.ServiceProvider.GetRequiredService<IUsageCounterStore>();
        await unit.ExecuteAsync(token => counters.TryAddAsync(UsageScope.ForUser(new UserId(user)), bytes, null, token), default);
    }

    private sealed record Familia(Guid Space, Guid Root, Guid Lucia);

    /// <summary>A shared Space owned by "lucia", created by the superadmin "root" over HTTP.</summary>
    private static async Task<Familia> FamiliaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Familia", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new Familia(body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static CurrentPrincipal AsUser(Guid user) => new(PrincipalType.User, user, user, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>There is no upload by REST in E2: the content is stored and committed with the ingestion facade, as Ingest does.</summary>
    private static async Task<CommitVersionResult> CommitAsync(OidcTestHost host, Familia familia, string name, int size, char fill)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var content = System.Text.Encoding.UTF8.GetBytes(new string(fill, size));
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        return await ingestion.CommitVersionAsync(AsUser(familia.Lucia),
            new CommitVersionRequest(familia.Root, name, hash, content.Length, new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), null), default);
    }

    // Escenario: la cuota del Espacio por debajo del uso (se puede leer, no se puede subir)
    [Fact]
    public async Task A_Space_quota_below_the_usage_is_accepted_reading_still_works_and_a_new_Version_is_QuotaExceeded_space()
    {
        await using var host = await StartAsync();
        var familia = await FamiliaAsync(host);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(host, familia, "big.bin", 800, 'a'));

        var set = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{familia.Space}/quota", new { quotaBytes = 500L }, await LoginAsync(host, "root"));
        var read = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{familia.Space}", null, await LoginAsync(host, "lucia"));
        var next = await CommitAsync(host, familia, "more.bin", 1, 'b');

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = await JsonAsync(read);
        Assert.Equal((800L, 500L), (body.GetProperty("usedBytes").GetInt64(), body.GetProperty("quotaBytes").GetInt64()));
        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(next).Scope);
    }

    // Escenario: la papelera cuenta
    [Fact]
    public async Task What_is_in_the_trash_still_counts_in_my_storage()
    {
        await using var host = await StartAsync();
        var familia = await FamiliaAsync(host);
        var file = Assert.IsType<CommitVersionResult.Created>(await CommitAsync(host, familia, "a.bin", 300, 'a')).NodeId;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(token =>
                scope.ServiceProvider.GetRequiredService<INodeRepository>().TrashSubtreeAsync(new NodeId(file),
                    new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, familia.Lucia, new UserId(familia.Lucia)), DateTimeOffset.UtcNow, token), default);
        }

        var response = await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(300L, body.GetProperty("usedBytes").GetInt64());
        var space = body.GetProperty("spaces").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == familia.Space);
        Assert.Equal(300L, space.GetProperty("usedBytes").GetInt64());
    }

    // Escenario: el superadmin fija la cuota de un usuario
    [Fact]
    public async Task The_superadmin_sets_the_quota_of_a_user_and_it_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);

        var response = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{lucia.Value}/quota", new { quotaBytes = 2_000_000_000L }, await LoginAsync(host, "root"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2_000_000_000L, await QuotaOfAsync(host, lucia.Value));
        var changed = Assert.Single(await AuditAsync(host), r => r.Action == "storage.quota.changed");
        Assert.Equal(lucia.Value.ToString(), changed.TargetId, ignoreCase: true);
        var data = JsonDocument.Parse(changed.Details).RootElement.GetProperty("data");
        Assert.Equal(("user", "none", "2000000000"),
            (data.GetProperty("scope").GetString(), data.GetProperty("previousQuotaBytes").GetString(), data.GetProperty("quotaBytes").GetString()));
    }

    // Escenario: un admin intenta fijar la cuota de otro admin
    [Fact]
    public async Task An_admin_cannot_set_the_quota_of_another_admin_and_the_denial_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var otto = await SeedUserAsync(host, "otto", IdentityRole.Admin);

        var put = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{otto.Value}/quota", new { quotaBytes = 5L }, await LoginAsync(host, "ana"));
        var get = await SendAsync(host, HttpMethod.Get, $"/api/admin/users/{otto.Value}/storage", null, await LoginAsync(host, "ana"));

        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (put.StatusCode, await CodeAsync(put)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (get.StatusCode, await CodeAsync(get)));
        Assert.Null(await QuotaOfAsync(host, otto.Value));
        Assert.Contains(await AuditAsync(host), r => r.Action == "storage.access.denied" && r.Outcome == "Denied");
    }

    [Fact]
    public async Task A_plain_user_cannot_manage_quotas_not_even_a_space_quota_and_an_unknown_user_is_404()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var bearer = await LoginAsync(host, "lucia");

        var own = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{lucia.Value}/quota", new { quotaBytes = 5L }, bearer);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Familia", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        var spaceId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var space = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{spaceId}/quota", new { quotaBytes = 5L }, bearer);
        var unknown = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{Guid.NewGuid()}/quota", new { quotaBytes = 5L }, await LoginAsync(host, "root"));

        Assert.Equal("user_not_manageable", await CodeAsync(own));
        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (space.StatusCode, await CodeAsync(space)));
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Null(await QuotaOfAsync(host, lucia.Value));
    }

    [Fact]
    public async Task A_negative_quota_is_invalid_quota()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);

        var response = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{lucia.Value}/quota", new { quotaBytes = -1L }, await LoginAsync(host, "root"));

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_quota"), (response.StatusCode, await CodeAsync(response)));
    }

    // Escenario: cuota por debajo del uso
    [Fact]
    public async Task A_quota_below_the_usage_is_accepted_and_my_storage_reports_the_capped_percent()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        await AddUsageAsync(host, lucia.Value, 800);
        var set = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{lucia.Value}/quota", new { quotaBytes = 500L }, await LoginAsync(host, "root"));

        var mine = await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, await LoginAsync(host, "lucia"));
        var asAdmin = await SendAsync(host, HttpMethod.Get, $"/api/admin/users/{lucia.Value}/storage", null, await LoginAsync(host, "root"));

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        var body = await JsonAsync(mine);
        Assert.Equal((800L, 500L, 100.0), (body.GetProperty("usedBytes").GetInt64(), body.GetProperty("quotaBytes").GetInt64(), body.GetProperty("percent").GetDouble()));
        Assert.Equal(JsonValueKind.Array, body.GetProperty("spaces").ValueKind);
        var admin = await JsonAsync(asAdmin);
        Assert.Equal(800L, admin.GetProperty("usedBytes").GetInt64());
        Assert.Equal(lucia.Value, admin.GetProperty("userId").GetGuid());
    }

    // Escenario (0100): lo reservado se ve en mi almacenamiento, en el Espacio y en la vista del administrador
    [Fact]
    public async Task Reserved_bytes_are_reported_in_my_storage_the_Space_and_the_admin_view()
    {
        await using var host = await StartAsync();
        var familia = await FamiliaAsync(host);
        Assert.IsType<CommitVersionResult.Created>(await CommitAsync(host, familia, "a.bin", 40, 'a'));
        await ReserveAsync("User", familia.Lucia, 10);
        await ReserveAsync("Space", familia.Space, 7);

        var mine = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, await LoginAsync(host, "lucia")));
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{familia.Space}", null, await LoginAsync(host, "lucia")));
        var admin = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/admin/users/{familia.Lucia}/storage", null, await LoginAsync(host, "root")));

        Assert.Equal((40L, 10L), (mine.GetProperty("usedBytes").GetInt64(), mine.GetProperty("reservedBytes").GetInt64()));
        Assert.Equal(7L, mine.GetProperty("spaces").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == familia.Space).GetProperty("reservedBytes").GetInt64());
        Assert.Equal((40L, 7L), (space.GetProperty("usedBytes").GetInt64(), space.GetProperty("reservedBytes").GetInt64()));
        Assert.Equal((40L, 10L), (admin.GetProperty("usedBytes").GetInt64(), admin.GetProperty("reservedBytes").GetInt64()));
    }

    // Escenario (0100): un administrador no ve lo reservado de otro administrador
    [Fact]
    public async Task An_admin_does_not_see_the_reservations_of_another_admin()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var otto = await SeedUserAsync(host, "otto", IdentityRole.Admin);
        await ReserveAsync("User", otto.Value, 10);

        var get = await SendAsync(host, HttpMethod.Get, $"/api/admin/users/{otto.Value}/storage", null, await LoginAsync(host, "ana"));

        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (get.StatusCode, await CodeAsync(get)));
        Assert.Contains(await AuditAsync(host), r => r.Action == "storage.access.denied" && r.Outcome == "Denied");
    }

    [Fact]
    public async Task My_storage_requires_authentication()
    {
        await using var host = await StartAsync();

        var response = await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Q152 (storage.md 9): a Token gets the totals of its user and only the own Spaces whose root it can read
    [Theory]
    [InlineData("casaRoot", "read", "Casa")]
    [InlineData("folder", "read", "")]
    [InlineData("casaRoot", "history", "")]
    public async Task A_token_gets_the_totals_and_only_the_spaces_whose_root_it_can_read(string scope, string action, string expected)
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var root = await LoginAsync(host, "root");
        var casa = await JsonAsync(await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Casa", ownerUserId = lucia.Value }, root));
        await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Trabajo", ownerUserId = lucia.Value }, root);
        var casaRoot = casa.GetProperty("rootNodeId").GetGuid();
        var session = await LoginAsync(host, "lucia");
        var folder = (await JsonAsync(await SendAsync(host, HttpMethod.Post, $"/api/nodes/{casaRoot}/folders", new { name = "Fotos" }, session))).GetProperty("id").GetGuid();
        await AddUsageAsync(host, lucia.Value, 700);
        var created = await JsonAsync(await SendAsync(host, HttpMethod.Post, "/api/tokens",
            new { name = "ai", kind = "api_key", scopeNodeIds = new[] { scope == "folder" ? folder : casaRoot }, scopeActions = new[] { action }, expiresAt = DateTimeOffset.UtcNow.AddDays(30) }, session));

        var response = await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, created.GetProperty("token").GetString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(700L, body.GetProperty("usedBytes").GetInt64());
        Assert.Equal(expected, string.Join(",", body.GetProperty("spaces").EnumerateArray().Select(s => s.GetProperty("name").GetString())));
        Assert.DoesNotContain(await AuditAsync(host), r => r.Action is "storage.access.denied" or "storage.superadmin.access");

        var all = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, session));
        Assert.Equal(["Casa", "Trabajo"], all.GetProperty("spaces").EnumerateArray().Select(s => s.GetProperty("name").GetString()).Where(n => n is "Casa" or "Trabajo"));
    }
}
