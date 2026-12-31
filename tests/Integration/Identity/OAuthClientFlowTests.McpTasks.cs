using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks are experimental in the SDK.

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0307: a task belongs to the grant that asked for it, not to its user.</summary>
public sealed partial class OAuthClientFlowTests
{
    [Fact]
    public async Task For_another_grant_of_the_same_user_the_task_does_not_exist()
    {
        await using var host = await StartAsync(settings: new() { ["Mcp:Enabled"] = "true" });
        var (admin, _, first) = await McpClientAsync(host);
        var second = await RegisterAsync(host, admin, "Otro", [Loopback], ["dc.mcp", "offline_access"]);
        var ana = await SeedUserAsync(host, "ana", GlobalRole.User);
        var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Casa", ownerUserId = ana.Value }, admin);
        var root = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid();
        var folder = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{root}/folders", new { name = "2024" },
            await LoginAsync(host, "ana"));
        var node = (await JsonAsync(folder)).GetProperty("id").GetGuid();
        using var browser = await SignedInAsync(host, "ana");

        async Task<McpClient> ConnectAsync(string clientId)
        {
            var (verifier, challenge) = Pkce();
            var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
            var accepted = await ScopedConsentAsync(browser, requestId, new[] { root }, ["read", "delete"]);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var callback = (await browser.GetAsync((await JsonAsync(accepted)).GetProperty("redirectUri").GetString()!)).Headers.Location!;
            var tokens = await TokensAsync(await TokenAsync(host,
                With(CodeGrant(clientId, LoopbackRequest, Query(callback, "code")!, verifier), McpResource)));
            return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {tokens.Access}" },
            }, host.SecureClient()));
        }

        await using var owner = await ConnectAsync(first);
        await using var other = await ConnectAsync(second);
        var created = await owner.CallToolAsTaskAsync(new CallToolRequestParams
        {
            Name = "delete_node",
            Arguments = new Dictionary<string, JsonElement> { ["nodeId"] = JsonSerializer.SerializeToElement(node) },
        });
        Assert.True(created.IsTask);
        var id = created.TaskCreated!.TaskId;

        var read = await Assert.ThrowsAsync<McpProtocolException>(async () => await other.GetTaskAsync(id));
        var cancel = await Assert.ThrowsAsync<McpProtocolException>(async () => await other.CancelTaskAsync(id));
        var unknown = await Assert.ThrowsAsync<McpProtocolException>(async () => await other.GetTaskAsync(Guid.NewGuid().ToString()));

        Assert.Equal((unknown.ErrorCode, unknown.Message), (read.ErrorCode, read.Message));
        Assert.Equal((unknown.ErrorCode, unknown.Message), (cancel.ErrorCode, cancel.Message));
        Assert.IsType<WorkingTaskResult>(await owner.GetTaskAsync(id));
    }
}
