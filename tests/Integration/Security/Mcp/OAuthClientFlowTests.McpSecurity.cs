using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Row 20 of mcp.md §11 (issue 0296).</summary>
public sealed partial class OAuthClientFlowTests
{
    [Fact]
    public async Task The_manage_user_of_a_superadmin_grant_on_his_own_space_waits_for_his_approval_in_the_PWA()
    {
        await using var host = await StartAsync(settings: new() { ["Mcp:Enabled"] = "true" });
        var (admin, _, clientId) = await McpClientAsync(host);
        using var browser = await SignedInAsync(host, "diego");
        var bearer = await LoginAsync(host, "diego");
        var adminId = (await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me", null, bearer))).GetProperty("id").GetGuid();
        var root = (await JsonAsync(await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Raíz", ownerUserId = adminId }, bearer)))
            .GetProperty("rootNodeId").GetGuid();
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
        var accepted = await ScopedConsentAsync(browser, requestId, new[] { root }, ["read", "write", "delete"]);
        var callback = (await browser.GetAsync((await JsonAsync(accepted)).GetProperty("redirectUri").GetString()!)).Headers.Location!;
        var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, Query(callback, "code")!, verifier), McpResource)));
        await using var ai = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {tokens.Access}" },
        }, host.SecureClient()));

        var asked = await ai.CallToolAsync("manage_user", new Dictionary<string, object?>
        {
            ["operation"] = "create", ["userName"] = "nuevo", ["displayName"] = "Nuevo",
        });

        Assert.Equal("approval_required", asked.StructuredContent!.Value.GetProperty("status").GetString());
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        Assert.DoesNotContain("nuevo", (await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/admin/users", null, bearer))).GetRawText());
        // Not with the grant of the AI: only his Session of the PWA approves.
        using var byClient = await SendAsync(host, HttpMethod.Post, $"/api/approvals/{id}/approve", new { }, tokens.Access);
        Assert.False(byClient.IsSuccessStatusCode);
        await DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World.ApproveAsync(host, bearer, id);
        Assert.Contains("nuevo", (await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/admin/users", null, bearer))).GetRawText());
    }
}
