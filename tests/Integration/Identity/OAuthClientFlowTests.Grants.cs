using System.Net;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0259: the client grant behind the Sessions of third-party clients, over HTTP with PostgreSQL and OpenIddict.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string GrantScopes = "openid offline_access dc.api";

    private sealed record Granted(string Admin, UserId Diego, string ClientId, string Access, string Refresh, ClientGrant Grant);

    private static async Task<Granted> GrantedAsync(OidcTestHost host)
    {
        var (admin, diego) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        var tokens = await AuthorizeAsync(host, browser, clientId, GrantScopes, Https);
        return new Granted(admin, diego, clientId, tokens.Access, tokens.Refresh, (await GrantAsync(host, diego, clientId))!);
    }

    private static async Task<T> WithAsync<TService, T>(OidcTestHost host, Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static Task<ClientGrant?> GrantAsync(OidcTestHost host, UserId user, string clientId) =>
        WithAsync<IClientGrantRepository, ClientGrant?>(host, g => g.GetActiveAsync(user, clientId, CancellationToken.None));

    private static Task<bool> MarkRevokedAsync(OidcTestHost host, ClientGrant grant) =>
        WithAsync<IClientGrantRepository, bool>(host, g => g.RevokeAsync(grant.Id, grant.UserId, DateTimeOffset.UtcNow, CancellationToken.None));

    private static async Task<JsonElement> PrincipalAsync(OidcTestHost host, string bearer)
    {
        var response = await host.GetPrincipalAsync(bearer, secure: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    // An ai Token has no REST route that shows its principal (0261): ask the use case /mcp will call.
    private static async Task<bool> OutOfBandAsync(OidcTestHost host, string secret)
    {
        using var scope = host.Factory.Services.CreateScope();
        var validated = await scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Application.Tokens.ValidateToken>()
            .ExecuteAsync(secret, acceptsAiTokens: true, null, CancellationToken.None);
        return validated.Principal!.RequireOutOfBandApproval;
    }

    private static async Task<HttpStatusCode> StatusOfAsync(OidcTestHost host, string bearer) =>
        (await host.GetPrincipalAsync(bearer, secure: true)).StatusCode;

    private static async Task<List<(string Action, Guid? TargetId, string Details)>> DetailsAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        return [.. entries.Select(e => (e.Action, e.TargetId, e.DetailsJson))];
    }

    private static IEnumerable<string?> Strings(JsonElement scope, string name) => scope.GetProperty(name).EnumerateArray().Select(e => e.GetString());

    // Escenario: la Sesion lleva el alcance de la concesion, y un cambio se aplica en la siguiente peticion
    [Fact]
    public async Task The_Session_carries_the_scope_of_the_grant_and_a_change_applies_to_the_same_access_token()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var before = await PrincipalAsync(host, granted.Access);
        Assert.Equal(("OAuthClient", granted.ClientId, granted.Grant.Id.Value),
            (before.GetProperty("sessionKind").GetString(), before.GetProperty("clientId").GetString(), before.GetProperty("grantId").GetGuid()));
        Assert.Equal(granted.Grant.Scope.ScopeNodeIds, before.GetProperty("scope").GetProperty("scopeNodeIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal(["read"], Strings(before.GetProperty("scope"), "scopeActions"));
        Assert.False(before.GetProperty("requireOutOfBandApproval").GetBoolean());

        var other = Guid.NewGuid();
        var grant = (await GrantAsync(host, granted.Diego, granted.ClientId))!;
        var version = grant.Version;
        grant.Update([other], ["read", "write"], [], requireOutOfBandApproval: true, maxNodes: 50, DateTimeOffset.UtcNow);
        Assert.True(await WithAsync<IClientGrantRepository, bool>(host, g => g.UpdateIfVersionAsync(grant, version, CancellationToken.None)));

        var after = await PrincipalAsync(host, granted.Access);
        Assert.Equal([other], after.GetProperty("scope").GetProperty("scopeNodeIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal(["read", "write"], Strings(after.GetProperty("scope"), "scopeActions").Order(StringComparer.Ordinal));
        Assert.True(after.GetProperty("requireOutOfBandApproval").GetBoolean());
    }

    // Escenario: revocar la concesion
    [Fact]
    public async Task Revoking_the_grant_closes_the_Session_and_neither_token_works_again()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);

        Assert.True(await WithAsync<RevokeClientGrant, bool>(host,
            u => u.ExecuteAsync(granted.Grant.Id.Value, granted.Diego, "user_request", null, CancellationToken.None)));

        // Closed by the revocation itself, before any request would close it on the way in.
        Assert.Equal(SessionStatus.Revoked, Assert.Single(await SessionsAsync(host, granted.ClientId)).Status);
        await AssertInvalidGrantAsync(await RefreshAsync(host, granted.ClientId, granted.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, granted.Access));
        var audit = Assert.Single(await DetailsAsync(host, "identity.client_grant.revoked"));
        Assert.Equal(granted.Grant.Id.Value, audit.TargetId);
        Assert.Contains("user_request", audit.Details);
    }

    // Escenario: autorizacion de un tercero sin dc_grant
    [Fact]
    public async Task An_access_token_of_a_third_party_without_dc_grant_is_401_and_its_Session_is_revoked()
    {
        await using var host = await StartAsync();
        var user = Guid.NewGuid();
        var session = Guid.NewGuid();
        var access = await host.MintAsync("oauth_client", user, sessionId: session, withGrant: false);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, access));

        var stored = await WithAsync<OidcDbContext, string?>(host, async db =>
            (await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking().SingleAsync(a => a.Id == session)).Status);
        Assert.Equal(OpenIddictConstants.Statuses.Revoked, stored);
    }

    // A revocation that only got as far as marking the grant, or a Session issued while it ran.
    [Fact]
    public async Task With_the_grant_marked_revoked_a_surviving_Session_cannot_refresh()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        Assert.True(await MarkRevokedAsync(host, granted.Grant));

        var response = await RefreshAsync(host, granted.ClientId, granted.Refresh);
        await AssertInvalidGrantAsync(response);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, granted.Access));
    }

    [Fact]
    public async Task A_code_exchanged_after_the_grant_was_revoked_is_invalid_grant()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        using var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();
        var response = await browser.GetAsync(AuthorizeUrl(granted.ClientId, Https, GrantScopes, challenge));
        var code = Query(response.Headers.Location!, "code")!;

        Assert.True(await MarkRevokedAsync(host, granted.Grant)); // only the grant: the authorization of the code stays valid

        await AssertInvalidGrantAsync(await TokenAsync(host, CodeGrant(granted.ClientId, Https, code, verifier)));
    }

    // Escenario: dos concesiones vivas para el mismo par
    [Fact]
    public async Task The_database_accepts_only_one_live_grant_per_user_and_client()
    {
        await using var host = await StartAsync();
        var user = await SeedUserAsync(host, "lucia", GlobalRole.User);
        ClientGrant New() => ClientGrant.Create(ClientGrantId.New(), user, "cliente", [Guid.NewGuid()], ["read"], ["openid"],
            requireOutOfBandApproval: false, maxNodes: 50, DateTimeOffset.UtcNow);
        Task<bool> Add(ClientGrant grant) => WithAsync<IClientGrantRepository, bool>(host, g => g.AddAsync(grant, CancellationToken.None));

        var added = await Task.WhenAll(Add(New()), Add(New()));

        Assert.Single(added, a => a);
        var live = (await GrantAsync(host, user, "cliente"))!;
        Assert.False(await WithAsync<IClientGrantRepository, bool>(host, g => g.UpdateIfVersionAsync(live, live.Version + 1, CancellationToken.None)));
        Assert.True(await MarkRevokedAsync(host, live));
        Assert.False(await MarkRevokedAsync(host, live));
        Assert.False(await WithAsync<IClientGrantRepository, bool>(host, g => g.UpdateIfVersionAsync(live, live.Version, CancellationToken.None)));
        Assert.Null(await GrantAsync(host, user, "cliente"));
        Assert.True(await Add(New()));
    }

    // Escenario: deshabilitar un cliente revoca las concesiones de todos sus usuarios
    [Fact]
    public async Task Disabling_a_client_revokes_the_grants_of_both_users()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var clientId = await RegisterAsync(host, admin, "Cliente", [Https], ["openid", "offline_access", "dc.api"]);
        using var browser = await SignedInAsync(host, "diego");
        using var other = await SignedInAsync(host, "lucia");
        var first = await AuthorizeAsync(host, browser, clientId, GrantScopes, Https);
        var second = await AuthorizeAsync(host, other, clientId, GrantScopes, Https);

        var response = await SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{clientId}/disable", null, admin);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await GrantAsync(host, diego, clientId));
        Assert.Null(await GrantAsync(host, lucia, clientId));
        var audit = await DetailsAsync(host, "identity.client_grant.revoked");
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a => Assert.Contains("client_disabled", a.Details));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, first.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, second.Access));
    }

    // Escenario: migracion de las Sesiones anteriores a las concesiones
    [Fact]
    public async Task The_migration_closes_third_party_Sessions_without_grant_once_and_keeps_first_party_ones()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        await WithAsync<IdentityDbContext, int>(host, db => db.ClientGrants.ExecuteDeleteAsync());
        Task<int> Migrate() => WithAsync<RevokeSessionsWithoutGrant, int>(host, u => u.ExecuteAsync(CancellationToken.None));

        Assert.Equal(1, await Migrate());
        Assert.Equal(0, await Migrate());

        await AssertInvalidGrantAsync(await RefreshAsync(host, granted.ClientId, granted.Refresh));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, granted.Admin));
        var audit = Assert.Single(await DetailsAsync(host, "identity.session.revoked"));
        Assert.Contains("grant_migration", audit.Details);
    }

    // Escenario: requireOutOfBandApproval de un Token ai
    [Fact]
    public async Task The_owner_turns_off_out_of_band_approval_of_an_ai_Token_and_it_applies_to_the_next_request()
    {
        await using var host = await StartAsync();
        var node = Guid.NewGuid();
        await SeedUserAsync(host, "diego", GlobalRole.User, node);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var diego = await LoginAsync(host, "diego");
        var issued = await SendAsync(host, HttpMethod.Post, "/api/tokens", new Dictionary<string, object?>
        {
            ["name"] = "agente", ["kind"] = "ai", ["scopeNodeIds"] = new[] { node }, ["scopeActions"] = new[] { "read" },
            ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30),
        }, diego);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var body = await JsonAsync(issued);
        var (id, secret) = (body.GetProperty("id").GetGuid(), body.GetProperty("token").GetString()!);
        Assert.True(await OutOfBandAsync(host, secret));
        Task<HttpResponseMessage> Patch(string bearer) =>
            SendAsync(host, HttpMethod.Patch, $"/api/tokens/{id}", new { requireOutOfBandApproval = false }, bearer);

        await AssertProblemAsync(await Patch(await LoginAsync(host, "lucia")), HttpStatusCode.NotFound, "token_not_found");
        Assert.Single(await DetailsAsync(host, "identity.access.denied"), a => a.TargetId == id);
        Assert.Equal(HttpStatusCode.NoContent, (await Patch(diego)).StatusCode);

        Assert.False(await OutOfBandAsync(host, secret));
        Assert.Equal(id, Assert.Single(await DetailsAsync(host, "identity.token.updated")).TargetId);
        var listed = Assert.Single((await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/tokens", null, diego))).EnumerateArray());
        Assert.False(listed.GetProperty("requireOutOfBandApproval").GetBoolean());
    }

    [Fact]
    public async Task No_log_contains_the_folders_of_a_grant()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await StartAsync(logs: logs);
        var granted = await GrantedAsync(host);
        await PrincipalAsync(host, granted.Access);
        await WithAsync<RevokeClientGrant, bool>(host,
            u => u.ExecuteAsync(granted.Grant.Id.Value, granted.Diego, "user_request", null, CancellationToken.None));
        await StatusOfAsync(host, granted.Access);

        Assert.NotEmpty(logs.Messages);
        var node = Assert.Single(granted.Grant.Scope.ScopeNodeIds).ToString();
        Assert.DoesNotContain(logs.Messages, m => m.Contains(node, StringComparison.OrdinalIgnoreCase));
    }

    // A revocation left halfway: the grant is marked and the OpenIddict authorization is still valid.
    [Fact]
    public async Task A_remembered_approval_without_a_live_grant_asks_again_and_no_code_is_issued()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        using var browser = await SignedInAsync(host, "diego");
        Assert.True(await MarkRevokedAsync(host, granted.Grant));

        await ConsentRequiredAsync(browser, AuthorizeUrl(granted.ClientId, Https, GrantScopes, Pkce().Challenge));
        var silent = await browser.GetAsync(AuthorizeUrl(granted.ClientId, Https, GrantScopes, Pkce().Challenge) + "&prompt=none");
        Assert.Equal("consent_required", Query(silent.Headers.Location!, "error"));
    }
}
