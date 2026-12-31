using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0263 (identity.md 15.5): the AI connections of a user, over PostgreSQL and OpenIddict.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string Connections = "/api/me/connections";

    private static async Task<HttpResponseMessage> PutConnectionAsync(OidcTestHost host, string bearer, Guid grantId, object body, int? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{Connections}/{grantId}") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is { } version)
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await host.SecureClient().SendAsync(request);
    }

    private static async Task<JsonElement> SingleConnectionAsync(OidcTestHost host, string bearer)
    {
        var response = await SendAsync(host, HttpMethod.Get, Connections, null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await JsonAsync(response)).EnumerateArray());
    }

    [Fact]
    public async Task The_owner_reduces_the_scope_and_the_next_request_of_the_client_no_longer_reaches_the_folder()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var diego = await LoginAsync(host, "diego");
        var grantId = granted.Grant.Id.Value;
        var kept = ConsentFolders[granted.Diego.Value];
        var removed = Guid.NewGuid();
        await SeedOwnedNodeAsync(host, granted.Diego, "removed", removed);

        var listed = await SingleConnectionAsync(host, diego);
        Assert.Equal((grantId, granted.ClientId, "Cliente", 1, 1), (listed.GetProperty("grantId").GetGuid(),
            listed.GetProperty("client").GetProperty("clientId").GetString(), listed.GetProperty("client").GetProperty("displayName").GetString(),
            listed.GetProperty("activeSessions").GetInt32(), listed.GetProperty("version").GetInt32()));
        Assert.EndsWith($"consent {kept:N}", Assert.Single(listed.GetProperty("nodes").EnumerateArray()).GetProperty("path").GetString());
        Assert.False(string.IsNullOrEmpty(listed.GetProperty("client").GetProperty("redirectHost").GetString()));

        var widened = await PutConnectionAsync(host, diego, grantId,
            new { scopeNodeIds = new[] { kept, removed }, scopeActions = new[] { "read", "write" }, requireOutOfBandApproval = false }, ifMatch: 1);
        Assert.Equal((HttpStatusCode.OK, 2), (widened.StatusCode, (await JsonAsync(widened)).GetProperty("version").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{removed}", null, granted.Access)).StatusCode);
        Assert.False((await PrincipalAsync(host, granted.Access)).GetProperty("requireOutOfBandApproval").GetBoolean());

        var reduced = await PutConnectionAsync(host, diego, grantId,
            new { scopeNodeIds = new[] { kept }, scopeActions = new[] { "read" }, requireOutOfBandApproval = true }, ifMatch: 2);
        Assert.Equal((HttpStatusCode.OK, 3), (reduced.StatusCode, (await JsonAsync(reduced)).GetProperty("version").GetInt32()));

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{removed}", null, granted.Access)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{kept}", null, granted.Access)).StatusCode);
        var principal = await PrincipalAsync(host, granted.Access);
        Assert.True(principal.GetProperty("requireOutOfBandApproval").GetBoolean());
        Assert.Equal(["read"], Strings(principal.GetProperty("scope"), "scopeActions"));
        Assert.Equal(2, (await DetailsAsync(host, "identity.client_grant.updated")).Count(e => e.TargetId == grantId));

        object body = new { scopeNodeIds = new[] { kept }, scopeActions = new[] { "read" } };
        await AssertProblemAsync(await PutConnectionAsync(host, diego, grantId, body, ifMatch: null),
            HttpStatusCode.PreconditionRequired, "grant_version_required");
        await AssertProblemAsync(await PutConnectionAsync(host, diego, grantId, body, ifMatch: 2),
            HttpStatusCode.PreconditionFailed, "grant_version_mismatch");
        await AssertProblemAsync(await PutConnectionAsync(host, diego, grantId,
            new { scopeNodeIds = new[] { Guid.NewGuid() }, scopeActions = new[] { "read" } }, ifMatch: 3), HttpStatusCode.NotFound, "node_not_found");

        var both = await Task.WhenAll(PutConnectionAsync(host, diego, grantId, body, 3), PutConnectionAsync(host, diego, grantId, body, 3));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], both.Select(r => r.StatusCode).Order());
    }

    [Fact]
    public async Task Revoking_a_connection_ends_its_Sessions_and_access_tokens()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var diego = await LoginAsync(host, "diego");
        var path = $"{Connections}/{granted.Grant.Id.Value}";

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Delete, path, null, diego)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, granted.Access));
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(host, granted.ClientId, granted.Refresh)).StatusCode);
        Assert.All(await SessionsAsync(host, granted.ClientId), s => Assert.Equal("Revoked", s.Status.ToString()));
        Assert.Single(await DetailsAsync(host, "identity.client_grant.revoked"));
        Assert.Empty((await JsonAsync(await SendAsync(host, HttpMethod.Get, Connections, null, diego))).EnumerateArray());
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Delete, path, null, diego), HttpStatusCode.NotFound, "grant_not_found");
    }

    [Fact]
    public async Task Connections_are_only_for_their_owner_in_a_PWA_Session()
    {
        await using var host = await StartAsync();
        var granted = await GrantedAsync(host);
        var grantId = granted.Grant.Id.Value;
        await SeedUserAsync(host, "lucia", DeviceCloud.Identity.Domain.GlobalRole.Superadmin);
        var lucia = await LoginAsync(host, "lucia");
        object body = new { scopeNodeIds = new[] { ConsentFolders[granted.Diego.Value] }, scopeActions = new[] { "read" } };

        Assert.Empty((await JsonAsync(await SendAsync(host, HttpMethod.Get, Connections, null, lucia))).EnumerateArray());
        await AssertProblemAsync(await PutConnectionAsync(host, lucia, grantId, body, 1), HttpStatusCode.NotFound, "grant_not_found");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Delete, $"{Connections}/{grantId}", null, lucia),
            HttpStatusCode.NotFound, "grant_not_found");
        // The audit log folds the repeated denial over the same grant into one row.
        Assert.Single(await AuditAsync(host), r => r == new AuditRow("identity.access.denied", "Denied", grantId));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, granted.Access));

        var diego = await LoginAsync(host, "diego");
        var issued = await SendAsync(host, HttpMethod.Post, "/api/tokens", new Dictionary<string, object?>
        {
            ["name"] = "agente", ["kind"] = "ai", ["scopeNodeIds"] = new[] { ConsentFolders[granted.Diego.Value] }, ["scopeActions"] = new[] { "read" },
            ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30),
        }, diego);
        var token = (await JsonAsync(issued)).GetProperty("token").GetString()!;
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, Connections, null, granted.Access),
            HttpStatusCode.Forbidden, "interactive_session_required");
        // An ai Token does not even reach the route (issue 0261).
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, Connections, null, token),
            HttpStatusCode.Unauthorized, "token_kind_not_allowed");
    }
}
