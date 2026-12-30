using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0260 (identity.md 15.2): consent with scope, over PostgreSQL and OpenIddict.</summary>
public sealed partial class OAuthClientFlowTests
{
    private static Task<HttpResponseMessage> ScopedConsentAsync(HttpClient browser, string requestId, object? nodes, string[]? actions = null,
        bool? requireOutOfBandApproval = null, int? ifMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/consent")
        {
            Content = JsonContent.Create(new { requestId, approve = true, scopeNodeIds = nodes, scopeActions = actions, requireOutOfBandApproval, ifMatch }),
        };
        request.Headers.Add(AntiforgeryHeader, "1");
        return browser.SendAsync(request);
    }

    [Fact]
    public async Task The_consent_shows_who_asks_and_leaves_a_grant_with_the_marked_folder()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var folder = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, diego, "diego", folder);
        var clientId = await RegisterAsync(host, admin, "Asistente", ["https://ia.example.org/cb"], ["openid", "offline_access", "dc.api"]);
        var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, "https://ia.example.org/cb", "openid dc.api", challenge));

        var shown = await JsonAsync(await browser.GetAsync($"/api/auth/consent/{requestId}"));
        var client = shown.GetProperty("client");
        Assert.Equal(("Asistente", clientId, "ia.example.org"),
            (client.GetProperty("displayName").GetString(), client.GetProperty("clientId").GetString(), client.GetProperty("redirectHost").GetString()));
        Assert.Equal("diego", client.GetProperty("registeredBy").GetProperty("userName").GetString());
        Assert.True(client.TryGetProperty("registeredAt", out _));
        Assert.Equal(diego.Value, shown.GetProperty("user").GetProperty("id").GetGuid());

        await AssertProblemAsync(await ScopedConsentAsync(browser, requestId, null, ["read"]), HttpStatusCode.BadRequest, "grant_scope_required");
        var unknown = await ScopedConsentAsync(browser, requestId, new[] { Guid.NewGuid() }, ["read"]);
        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "node_not_found");

        // The ticket survives the failures and serves once.
        var accepted = await ScopedConsentAsync(browser, requestId, new[] { folder }, ["read", "history"], requireOutOfBandApproval: true);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await AssertInvalidAsync(await ScopedConsentAsync(browser, requestId, new[] { folder }, ["read"]), HttpStatusCode.BadRequest);
        var resume = (await JsonAsync(accepted)).GetProperty("redirectUri").GetString()!;
        var callback = (await browser.GetAsync(resume)).Headers.Location!;
        await ExchangeAsync(host, clientId, "https://ia.example.org/cb", Query(callback, "code")!, verifier);
        Assert.Single(await SessionsAsync(host, clientId));
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.client_grant.created" && a.Outcome == "Succeeded");

        // Remembered while the requested scopes fit in the granted ones.
        var again = await browser.GetAsync(AuthorizeUrl(clientId, "https://ia.example.org/cb", "openid dc.api", challenge));
        Assert.NotNull(Query(again.Headers.Location!, "code"));
        var wider = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, "https://ia.example.org/cb", "openid dc.api offline_access", challenge));
        var existing = (await JsonAsync(await browser.GetAsync($"/api/auth/consent/{wider}"))).GetProperty("existingGrant");
        Assert.Equal((1, true), (existing.GetProperty("version").GetInt32(), existing.GetProperty("requireOutOfBandApproval").GetBoolean()));
        var node = Assert.Single(existing.GetProperty("nodes").EnumerateArray().ToList());
        Assert.Equal(("Espacio diego", "/Espacio diego"), (node.GetProperty("name").GetString(), node.GetProperty("path").GetString()));
        await AssertProblemAsync(await ScopedConsentAsync(browser, wider, new[] { folder }, ["read"], ifMatch: 3),
            HttpStatusCode.PreconditionFailed, "grant_version_mismatch");
    }

    [Fact]
    public async Task Folders_without_permission_are_refused_and_a_denial_is_audited_without_touching_the_grant()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Asistente", [Https], ["openid", "dc.api"]);
        await SeedUserAsync(host, "ana", DeviceCloud.Identity.Domain.GlobalRole.User);
        var foreign = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, diego, "ajeno", foreign);
        var browser = await SignedInAsync(host, "ana");
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, Https, "openid dc.api", Pkce().Challenge));

        await AssertProblemAsync(await ScopedConsentAsync(browser, requestId, new[] { foreign }, ["read"]), HttpStatusCode.NotFound, "node_not_found");
        await AssertProblemAsync(await ScopedConsentAsync(browser, requestId, new[] { foreign }, ["read", "share"]),
            HttpStatusCode.BadRequest, "forbidden_scope_action");

        var callback = await ApproveAsync(browser, requestId, approve: false);
        Assert.Equal("access_denied", Query(callback, "error"));
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.consent.denied" && a.Outcome == "Denied");
        await AssertInvalidAsync(await ScopedConsentAsync(browser, requestId, new[] { foreign }, ["read"]), HttpStatusCode.BadRequest);
    }

    // Review of 0260

    [Fact]
    public async Task An_answered_ticket_written_another_way_is_still_answered()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Asistente", [Https], ["openid", "dc.api"]);
        var browser = await SignedInAsync(host, "diego");
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, Https, "openid dc.api", Pkce().Challenge));
        await ApproveAsync(browser, requestId, approve: false);

        foreach (var variant in new[] { requestId + " ", requestId + "=" })
            await AssertInvalidAsync(await ScopedConsentAsync(browser, variant, null), HttpStatusCode.BadRequest);
        await AssertInvalidAsync(await browser.GetAsync($"/api/auth/consent/{requestId}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_folder_the_user_reads_but_cannot_grant_is_denied_and_an_approval_adds_to_the_granted_scopes()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Asistente", [Https], ["openid", "offline_access", "dc.api"]);
        var ana = await SeedUserAsync(host, "ana", DeviceCloud.Identity.Domain.GlobalRole.User);
        var readable = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, diego, "ajeno", readable);
        var own = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, ana, "ana", own);
        var acl = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{readable}/acl/entries/user/{ana.Value}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, admin);
        Assert.True(acl.IsSuccessStatusCode, await acl.Content.ReadAsStringAsync());
        var browser = await SignedInAsync(host, "ana");
        string Url(string scopes) => AuthorizeUrl(clientId, Https, scopes, Pkce().Challenge);
        var requestId = await ConsentRequiredAsync(browser, Url("openid dc.api"));

        await AssertProblemAsync(await ScopedConsentAsync(browser, requestId, new[] { readable }, ["read"]),
            HttpStatusCode.Forbidden, "node_action_denied");
        await AssertProblemAsync(await ScopedConsentAsync(browser, requestId, new[] { Guid.NewGuid() }, ["read"]),
            HttpStatusCode.NotFound, "node_not_found");
        Assert.Equal(HttpStatusCode.OK, (await ScopedConsentAsync(browser, requestId, new[] { own }, ["read"])).StatusCode);
        var wider = await ConsentRequiredAsync(browser, Url("openid offline_access"));
        Assert.Equal(HttpStatusCode.OK, (await ScopedConsentAsync(browser, wider, new[] { own }, ["read"], ifMatch: 1)).StatusCode);

        // The union of what both approvals granted is remembered.
        var all = await browser.GetAsync(Url("openid offline_access dc.api"));
        Assert.NotNull(Query(all.Headers.Location!, "code"));
    }

    [Fact]
    public async Task Two_consents_at_once_leave_a_single_grant()
    {
        await using var host = await StartAsync();
        var (admin, diego) = await SuperadminAsync(host);
        var folder = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, diego, "diego", folder);
        var clientId = await RegisterAsync(host, admin, "Asistente", [Https], ["openid", "dc.api"]);
        var browser = await SignedInAsync(host, "diego");
        var url = AuthorizeUrl(clientId, Https, "openid dc.api", Pkce().Challenge);
        var first = await ConsentRequiredAsync(browser, url);
        var second = await ConsentRequiredAsync(browser, url);

        await using var holder = new NpgsqlConnection(host.ConnectionString);
        await holder.OpenAsync();
        var table = await ScalarAsync(holder, "SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE tablename = 'client_grants'");
        await using var transaction = await holder.BeginTransactionAsync();
        // Readers go on: both consents find no grant and then wait to insert theirs.
        await ScalarAsync(holder, $"LOCK TABLE {table} IN EXCLUSIVE MODE");
        var answers = new[]
        {
            ScopedConsentAsync(browser, first, new[] { folder }, ["read"]),
            ScopedConsentAsync(browser, second, new[] { folder }, ["read", "write"]),
        };
        await using var monitor = new NpgsqlConnection(host.ConnectionString);
        await monitor.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((long)(await ScalarAsync(monitor,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"))! < 2)
            Assert.True(DateTime.UtcNow < deadline, "The two consents never met at the insert.");
        await transaction.CommitAsync();

        var statuses = (await Task.WhenAll(answers)).Select(r => r.StatusCode).Order().ToArray();
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], statuses);
        Assert.Equal(1L, await ScalarAsync(monitor, $"SELECT count(*) FROM {table}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_client_disabled_or_a_user_deactivated_while_consenting_leaves_no_Session(bool disableClient)
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);
        var ana = await SeedUserAsync(host, "ana", DeviceCloud.Identity.Domain.GlobalRole.User);
        var folder = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, ana, "ana", folder);
        var clientId = await RegisterAsync(host, admin, "Asistente", [Https], ["openid", "dc.api"]);
        var browser = await SignedInAsync(host, "ana");
        var requestId = await ConsentRequiredAsync(browser, AuthorizeUrl(clientId, Https, "openid dc.api", Pkce().Challenge));
        var accepted = await ScopedConsentAsync(browser, requestId, new[] { folder }, ["read"]);
        var resume = (await JsonAsync(accepted)).GetProperty("redirectUri").GetString()!;

        var cut = await SendAsync(host, HttpMethod.Post,
            disableClient ? $"/api/admin/oauth-clients/{clientId}/disable" : $"/api/admin/users/{ana.Value}/deactivate", null, admin);
        Assert.True(cut.IsSuccessStatusCode);
        var response = await browser.GetAsync(resume);
        Assert.True((int)response.StatusCode < 500, $"{response.StatusCode}");

        Assert.True(response.Headers.Location is not { } location || !location.ToString().Contains("code=", StringComparison.Ordinal));
        Assert.DoesNotContain(await SessionsAsync(host, clientId), s => s.Status == SessionStatus.Active);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
