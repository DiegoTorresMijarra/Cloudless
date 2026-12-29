using System.Net;
using System.Text.Json.Nodes;

namespace S2.Spike.Tests;

public sealed class MetadataTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Theory]
    [InlineData(SpikeServer.BaseUrl)]
    [InlineData(SpikeServer.SecondBaseUrl)]
    public async Task ProtectedResourceMetadataFollowsTheRequestedPublicUrl(string publicUrl)
    {
        using var response = await server.Http(publicUrl).GetAsync("/.well-known/oauth-protected-resource/mcp");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal($"{publicUrl}/mcp", (string?)json["resource"]);
        Assert.Equal(publicUrl, ((string?)json["authorization_servers"]![0])!.TrimEnd('/'));
        Assert.Equal(["dc.mcp", "dc.delete", "offline_access"], Strings(json["scopes_supported"]));
        Assert.Equal(["header"], Strings(json["bearer_methods_supported"]));
        Assert.Equal("Device Cloud", (string?)json["resource_name"]);
    }

    [Fact]
    public async Task UnknownHostGetsTheCanonicalPublicUrl()
    {
        using var response = await server.Http("http://other.test").GetAsync("/.well-known/oauth-protected-resource/mcp");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(SpikeServer.Resource, (string?)json["resource"]);
    }

    [Fact]
    public async Task ThereIsNoRootAliasOfTheResourceMetadata()
    {
        using var metadata = await server.Http().GetAsync("/.well-known/oauth-protected-resource/mcp");
        using var response = await server.Http().GetAsync("/.well-known/oauth-protected-resource");

        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AuthorizationServerMetadataDescribesTheFlowWithoutDynamicRegistration()
    {
        using var response = await server.Http().GetAsync("/.well-known/oauth-authorization-server");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(SpikeServer.BaseUrl, ((string?)json["issuer"])!.TrimEnd('/'));
        Assert.Equal(SpikeServer.BaseUrl + "/connect/authorize", (string?)json["authorization_endpoint"]);
        Assert.Equal(SpikeServer.BaseUrl + "/connect/token", (string?)json["token_endpoint"]);
        Assert.Equal(["S256"], Strings(json["code_challenge_methods_supported"]));
        Assert.Contains("dc.mcp", Strings(json["scopes_supported"]));
        var methods = Strings(json["token_endpoint_auth_methods_supported"]);
        Assert.Contains("client_secret_basic", methods);
        Assert.Contains("client_secret_post", methods);
        Assert.Contains("none", methods);
        Assert.DoesNotContain("private_key_jwt", methods);
        Assert.Null(json["registration_endpoint"]);
        Assert.True((bool)json["client_id_metadata_document_supported"]!);
        Assert.True((bool)json["resource_indicators_supported"]!);
    }

    private static string[] Strings(JsonNode? node) =>
        node!.AsArray().Select(value => (string)value!).ToArray();
}
