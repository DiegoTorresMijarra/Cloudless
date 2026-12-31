using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace S2.Spike.Tests;

/// <summary>How MRTR support is seen per request, and how the call-tool filters compose with it.</summary>
public sealed class PipelineTests : IDisposable
{
    private const string Scopes = "dc.mcp dc.delete";

    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Theory]
    [InlineData("2026-07-28", true, "input_required")]
    [InlineData("2026-07-28", false, "approval_required")]
    // A stateless server cannot ask a legacy client anything, whatever it declares.
    [InlineData("2025-11-25", true, "approval_required")]
    [InlineData("2025-06-18", true, "approval_required")]
    public async Task SupportIsDecidedOnEachRequest(string protocol, bool elicitation, string expected)
    {
        var token = await server.AccessTokenAsync(Scopes);

        var message = await server.DeleteAsync(token, "node-2",
            capabilities: elicitation ? SpikeServer.Elicitation() : new JsonObject(), protocol: protocol);

        var actual = (string?)message["result"]?["resultType"] == "input_required"
            ? "input_required"
            : (string?)SpikeServer.ToolJson(message)["status"];
        Assert.Equal(expected, actual);
        Assert.Empty(server.Nodes.Deletions);
    }

    [Fact]
    public async Task UrlOnlyElicitationFallsBackToTheApprovalRequest()
    {
        var token = await server.AccessTokenAsync(Scopes);

        var message = await server.DeleteAsync(token, "node-2",
            capabilities: new JsonObject { ["elicitation"] = new JsonObject { ["url"] = new JsonObject() } });

        Assert.Equal("approval_required", (string?)SpikeServer.ToolJson(message)["status"]);
    }

    [Fact]
    public async Task LegacySdkClientWithElicitationGetsTheApprovalRequest()
    {
        var token = await server.AccessTokenAsync(Scopes);
        await using var client = await server.McpClientAsync(
            token, _ => throw new InvalidOperationException("asked"), protocol: "2025-11-25");

        var result = await client.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = "node-2" });

        Assert.Equal("2025-11-25", client.NegotiatedProtocolVersion);
        Assert.Contains("approval_required", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task InputRequiredCrossesEveryFilterWithoutBecomingAnError()
    {
        var token = await server.AccessTokenAsync(Scopes);

        var message = await server.DeleteAsync(token, "node-2", capabilities: SpikeServer.Elicitation());

        Assert.Equal("input_required", (string?)message["result"]?["resultType"]);
        Assert.Null(message["error"]);
        Assert.Equal(
            ["tasks>", "audit>", "client>", "client!InputRequiredException", "audit!InputRequiredException",
                "tasks!InputRequiredException"],
            server.Trace.Entries);
    }

    [Fact]
    public async Task FiltersRunInThisOrderOnANormalResult()
    {
        var token = await server.AccessTokenAsync(Scopes);

        await server.DeleteAsync(token, "node-2");

        Assert.Equal(["tasks>", "audit>", "client>", "client<", "audit<", "tasks<"], server.Trace.Entries);
    }

    [Fact]
    public async Task OurFiltersDoNotSeeACallThatAuthorizationRejects()
    {
        var token = await server.AccessTokenAsync("dc.mcp");

        await server.DeleteAsync(token, "node-2");

        Assert.Empty(server.Trace.Entries);
        await server.RpcAsync(token, "tools/call",
            new JsonObject { ["name"] = "list_children", ["arguments"] = new JsonObject { ["nodeId"] = "root" } },
            "list_children");
        Assert.NotEmpty(server.Trace.Entries);
    }
}
