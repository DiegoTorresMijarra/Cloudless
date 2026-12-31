using System.Net;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;

namespace S2.Spike.Tests;

/// <summary>The SDK client discovers the authorization server and runs the whole flow by itself.</summary>
public sealed class SdkOAuthFlowTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task SdkClientDiscoversAuthorizesAndSendsTheResource()
    {
        var registered = await server.RegisterAsync("loopback", "http://127.0.0.1/callback");
        Uri? authorizationUrl = null;
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(SpikeServer.Resource),
                TransportMode = HttpTransportMode.StreamableHttp,
                OAuth = new ClientOAuthOptions
                {
                    ClientId = registered.ClientId,
                    RedirectUri = new Uri("http://127.0.0.1:50123/callback"),
                    AuthorizationCallbackHandler = async (context, _) =>
                    {
                        authorizationUrl = context.AuthorizationUri;
                        using var response = await server.AuthorizeAsync(SpikeServer.Query(context.AuthorizationUri));
                        Assert.True(response.StatusCode == HttpStatusCode.Redirect, context.AuthorizationUri + " " + await response.Content.ReadAsStringAsync());
                        var query = SpikeServer.Query(response.Headers.Location!);
                        return new AuthorizationResult { Code = query["code"], Iss = query.GetValueOrDefault("iss"), State = query["state"] };
                    },
                },
            },
            server.Http(),
            ownsHttpClient: true);

        await using var client = await McpClient.CreateAsync(transport);
        var tools = await client.ListToolsAsync();

        Assert.Contains(tools, tool => tool.Name == "list_children");
        var parameters = SpikeServer.Query(authorizationUrl!);
        Assert.Equal(SpikeServer.Resource, parameters["resource"]);
        Assert.Equal("S256", parameters["code_challenge_method"]);
        Assert.Equal(["dc.delete", "dc.mcp", "offline_access"], parameters["scope"].Split(' ').Order());
    }
}
