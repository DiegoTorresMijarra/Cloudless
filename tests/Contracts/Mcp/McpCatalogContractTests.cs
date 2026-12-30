using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Agent.E2E;
using ModelContextProtocol;

namespace DeviceCloud.Contract.Tests.Mcp;

using Host = DeviceCloud.Agent.E2E.Host;

/// <summary>Discovery and catalog of /mcp as a third-party client sees them (issue 0295).</summary>
[Collection(McpServer.Collection)]
public sealed class McpCatalogContractTests(McpServer server)
{
    private static readonly string Snapshot = Path.Combine(Host.Repository, "tests", "Contracts", "Mcp", "mcp-tools.snapshot.json");

    [Fact]
    public async Task A_client_without_credential_discovers_the_authorization_server_and_completes_the_flow()
    {
        using var http = new HttpClient();
        var refused = await http.PostAsync($"{server.Url}/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var challenge = Assert.Single(refused.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        var address = System.Text.RegularExpressions.Regex.Match(challenge.Parameter!, "resource_metadata=\"([^\"]+)\"").Groups[1].Value;
        var metadata = JsonDocument.Parse(await http.GetStringAsync(address)).RootElement;
        Assert.Equal($"{server.Url}/mcp", metadata.GetProperty("resource").GetString());
        var issuer = Assert.Single(metadata.GetProperty("authorization_servers").EnumerateArray()).GetString()!;
        Assert.Equal($"{server.Url}/", issuer);
        var authorization = JsonDocument.Parse(await http.GetStringAsync($"{issuer}.well-known/openid-configuration")).RootElement;
        Assert.Equal(issuer, authorization.GetProperty("issuer").GetString());

        // The SDK client starts without token and follows that same path by itself.
        var user = await server.CreateUserAsync("ana");
        await using var session = await server.WithOAuthAsync(user, await McpServer.PersonalRootAsync(user));
        Assert.Equal(29, (await session.Client.ListToolsAsync()).Count);
    }

    [Fact]
    public async Task The_catalog_is_the_versioned_snapshot_of_29_tools()
    {
        var user = await server.CreateUserAsync("ana");
        await using var session = await server.WithTokenAsync(user, await McpServer.PersonalRootAsync(user));
        var tools = (await session.Client.ListToolsAsync()).Select(t => t.ProtocolTool).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(29, tools.Count);
        var catalog = new JsonArray([.. tools.Select(t => Sorted(JsonSerializer.SerializeToNode(new
        {
            name = t.Name,
            description = t.Description,
            inputSchema = t.InputSchema,
            annotations = t.Annotations,
        }, McpJsonUtilities.DefaultOptions)))]);
        var json = catalog.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }).ReplaceLineEndings("\n") + "\n";

        if (Environment.GetEnvironmentVariable("UPDATE_MCP_CATALOG") is not null)
        {
            Assert.True(Environment.GetEnvironmentVariable("CI") is null, "UPDATE_MCP_CATALOG cannot be used in CI.");
            await File.WriteAllTextAsync(Snapshot, json);
        }

        Assert.Equal((await File.ReadAllTextAsync(Snapshot)).ReplaceLineEndings("\n"), json);
    }

    /// <summary>Properties by name, so that the order of serialization does not count.</summary>
    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        _ => node?.DeepClone(),
    };
}
