using System.Net;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace S2.Spike.Tests;

/// <summary>Gherkin scenarios 1 and 2 of issue 0003.</summary>
public sealed class ToolAccessTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task AuthorizedClientCallsTheReadTool()
    {
        var token = await server.AccessTokenAsync("dc.mcp");
        await using var client = await server.McpClientAsync(token);

        var tool = Assert.Single(await client.ListToolsAsync(), t => t.Name == "list_children");
        Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);

        var result = await client.CallToolAsync("list_children", new Dictionary<string, object?> { ["nodeId"] = "root" });

        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        var names = JsonNode.Parse(text)!["items"]!.AsArray().Select(item => (string)item!["name"]!);
        Assert.Equal(["Documentos", "Fotos", "notas.txt"], names);
        Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);
    }

    [Fact]
    public async Task TokenWithoutTheScopeIsForbiddenAndLogged()
    {
        var token = await server.AccessTokenAsync("dc.other");

        var (response, _) = await server.RpcAsync(
            token, "tools/call",
            new JsonObject { ["name"] = "list_children", ["arguments"] = new JsonObject { ["nodeId"] = "root" } },
            "list_children");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(server.Log, line =>
            line.StartsWith("Warning") && line.Contains("MCP request rejected") && line.Contains("insufficient_scope"));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await using var client = await server.McpClientAsync(token);
        });
        Assert.Equal(HttpStatusCode.Forbidden, failure.StatusCode);
    }

    [Fact]
    public async Task RequestWithoutTokenIsChallengedTowardsTheResourceMetadata()
    {
        var (response, _) = await server.RpcAsync(null, "tools/list", []);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Contains(
            $"resource_metadata=\"{SpikeServer.BaseUrl}/.well-known/oauth-protected-resource/mcp\"",
            challenge.Parameter);
        Assert.Contains(server.Log, line => line.Contains("MCP request rejected") && line.Contains("missing_token"));
    }
}
