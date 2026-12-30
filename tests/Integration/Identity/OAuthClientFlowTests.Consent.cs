using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Identity.Contracts;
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
}
