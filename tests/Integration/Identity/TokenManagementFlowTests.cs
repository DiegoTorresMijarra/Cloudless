using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0031: list and revoke Tokens over HTTP with PostgreSQL (ADR-0017, integration layer). Users log in for real; Tokens are issued
/// through the API so that the secret is the one a client would hold.
/// </summary>
public sealed class TokenManagementFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly Guid Node = Guid.NewGuid();

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"tokmgmt_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    /// <summary>Issues a Token as the logged-in user and returns its id and complete secret.</summary>
    private static async Task<(Guid Id, string Secret)> IssueAsync(OidcTestHost host, string bearer, string kind = "api_key")
    {
        var response = await SendAsync(host, HttpMethod.Post, "/api/tokens", new Dictionary<string, object?>
        {
            ["name"] = "clave", ["kind"] = kind, ["scopeNodeIds"] = new[] { Node }, ["scopeActions"] = new[] { "read" },
            ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30),
        }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("token").GetString()!);
    }

    private static Task<HttpResponseMessage> RevokeAsync(OidcTestHost host, string bearer, Guid id) =>
        SendAsync(host, HttpMethod.Post, $"/api/tokens/{id}/revoke", null, bearer);

    private static Task<HttpResponseMessage> ListAsync(OidcTestHost host, string bearer, string query = "") =>
        SendAsync(host, HttpMethod.Get, "/api/tokens" + query, null, bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<List<(string Action, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    // Escenario: listar los propios Tokens
    [Fact]
    public async Task Diego_lists_his_usable_token_without_secret_or_hash_and_with_includeRevoked_both()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");
        var live = await IssueAsync(host, bearer);
        var dead = await IssueAsync(host, bearer, "ai");
        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(host, bearer, dead.Id)).StatusCode);

        var response = await ListAsync(host, bearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(live.Secret, raw);
        Assert.DoesNotContain(live.Secret[18..], raw);
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", raw, StringComparison.OrdinalIgnoreCase);
        var only = Assert.Single(JsonDocument.Parse(raw).RootElement.EnumerateArray());
        Assert.Equal(live.Id, only.GetProperty("id").GetGuid());
        Assert.Equal(live.Secret[6..18], only.GetProperty("prefix").GetString());
        Assert.Equal("api_key", only.GetProperty("kind").GetString());
        Assert.Equal(["read"], only.GetProperty("scopeActions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(JsonValueKind.Null, only.GetProperty("revokedAt").ValueKind);

        var all = await JsonAsync(await ListAsync(host, bearer, "?includeRevoked=true"));
        Assert.Equal(2, all.GetArrayLength());
        Assert.Equal(1, all.EnumerateArray().Count(t => t.GetProperty("revokedAt").ValueKind != JsonValueKind.Null));
    }

    // Escenario: revocar un Token propio
    [Fact]
    public async Task Diego_revokes_his_token_and_the_next_request_with_it_is_401_and_the_revocation_is_audited_without_secret()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");
        var token = await IssueAsync(host, bearer);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, token.Secret)).StatusCode);

        var revoke = await RevokeAsync(host, bearer, token.Id);

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        var after = await SendAsync(host, HttpMethod.Get, "/api/me", null, token.Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Equal("invalid_token", await CodeAsync(after));
        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.token.revoked");
        Assert.DoesNotContain(token.Secret[18..], audit.DetailsJson);
    }

    // Escenario: un admin consulta los Tokens de un user
    [Fact]
    public async Task An_admin_lists_the_tokens_of_lucia_and_revokes_one()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User, Node);
        await IdentityHttp.AssignAsync(host, anaId, lucia);
        var luciaToken = await IssueAsync(host, await LoginAsync(host, "lucia"));
        var admin = await LoginAsync(host, "ana");

        var list = await ListAsync(host, admin, $"?ownerId={lucia.Value}");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(luciaToken.Id, Assert.Single((await JsonAsync(list)).EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(host, admin, luciaToken.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/api/me", null, luciaToken.Secret)).StatusCode);
    }

    // Escenario: un user consulta Tokens ajenos
    [Fact]
    public async Task Lucia_listing_the_tokens_of_diego_is_403_user_not_manageable_and_audited()
    {
        await using var host = await StartAsync();
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        await IssueAsync(host, await LoginAsync(host, "diego"));

        var response = await ListAsync(host, await LoginAsync(host, "lucia"), $"?ownerId={diego.Value}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(response));
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.access.denied");
    }

    // Escenario: revocar un Token ajeno sin permiso
    [Fact]
    public async Task Lucia_revoking_the_token_of_diego_is_404_token_not_found_and_the_token_keeps_working()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var token = await IssueAsync(host, await LoginAsync(host, "diego"));

        var response = await RevokeAsync(host, await LoginAsync(host, "lucia"), token.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("token_not_found", await CodeAsync(response));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, token.Secret)).StatusCode);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.token.revoked");
    }

    // Escenario: revocar dos veces
    [Fact]
    public async Task Revoking_twice_is_409_token_already_revoked()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var bearer = await LoginAsync(host, "diego");
        var token = await IssueAsync(host, bearer);
        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(host, bearer, token.Id)).StatusCode);

        var second = await RevokeAsync(host, bearer, token.Id);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("token_already_revoked", await CodeAsync(second));
    }

    [Fact]
    public async Task A_Token_cannot_list_or_revoke_Tokens_because_it_is_not_an_interactive_session()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var token = await IssueAsync(host, await LoginAsync(host, "diego"));

        var list = await ListAsync(host, token.Secret);
        var revoke = await RevokeAsync(host, token.Secret, token.Id);

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("interactive_session_required", await CodeAsync(list));
        Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, token.Secret)).StatusCode);
    }

    [Fact]
    public async Task Without_authentication_listing_and_revoking_are_401()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await ListAsync(host, null!)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RevokeAsync(host, null!, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task RevokeAllByOwner_cuts_every_usable_token_of_the_owner_at_once()
    {
        await using var host = await StartAsync();
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User, Node);
        var admin = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "diego");
        var first = await IssueAsync(host, bearer);
        var second = await IssueAsync(host, bearer, "ai");

        int revoked;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            revoked = await scope.ServiceProvider.GetRequiredService<ITokenStore>().RevokeAllByOwnerAsync(diego, DateTimeOffset.UtcNow, admin, CancellationToken.None);

        Assert.Equal(2, revoked);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/api/me", null, first.Secret)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/api/me", null, second.Secret)).StatusCode);
    }
}
