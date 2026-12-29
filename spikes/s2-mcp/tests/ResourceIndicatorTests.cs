using System.Net;
using System.Text.Json.Nodes;

namespace S2.Spike.Tests;

/// <summary>RFC 8707 (ADR-0035): the token is bound to the /mcp resource.</summary>
public sealed class ResourceIndicatorTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task McpTokenCarriesTheResourceAsAudience()
    {
        var token = await server.AccessTokenAsync();

        var audience = SpikeServer.JwtPayload(token)["aud"]!;

        Assert.Equal($"\"{SpikeServer.Resource}\"", audience.ToJsonString());
    }

    [Fact]
    public async Task TokenForAnotherAudienceIsRejected()
    {
        var token = await server.AccessTokenAsync(resource: SpikeServer.BaseUrl + "/other");

        var (response, _) = await server.RpcAsync(token, "tools/list", []);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(server.Log, line => line.Contains("MCP request rejected") && line.Contains("invalid_token"));
    }

    [Fact]
    public async Task AuthorizationWithoutResourceIsInvalidTarget()
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");

        using var response = await server.AuthorizeAsync(
            SpikeServer.AuthorizationParameters(client, new string('a', 43), "dc.mcp", resource: null));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("invalid_target", SpikeServer.Query(response.Headers.Location!)["error"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SpikeServer.BaseUrl + "/other")]
    public async Task TokenRequestWithoutTheAuthorizedResourceIsInvalidTarget(string? resource)
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");
        var (code, verifier) = await server.CodeAsync(client, "dc.mcp");

        var (status, body) = await server.TokenAsync(SpikeServer.CodeExchange(client, code, verifier, resource));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_target", (string?)body["error"]);
    }

    [Fact]
    public async Task RefreshedTokenKeepsTheAudience()
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");
        var (code, verifier) = await server.CodeAsync(client);
        var (_, first) = await server.TokenAsync(SpikeServer.CodeExchange(client, code, verifier));
        Assert.NotNull((string?)first["refresh_token"]);

        var (status, body) = await server.TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = client.ClientId,
            ["refresh_token"] = (string)first["refresh_token"]!,
            ["resource"] = SpikeServer.Resource,
        });

        Assert.True(status == HttpStatusCode.OK, body.ToJsonString());
        var payload = SpikeServer.JwtPayload((string)body["access_token"]!);
        Assert.Equal(SpikeServer.Resource, (string?)payload["aud"]);
    }
}
