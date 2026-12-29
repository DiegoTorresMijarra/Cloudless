using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using S2.McpServer;

namespace S2.Spike.Tests;

/// <summary>Gherkin scenario 3 of issue 0003: one test per registration strategy without DCR.</summary>
public sealed class RegistrationTests : IDisposable
{
    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task PreregisteredPublicClientCompletesTheFlow()
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");

        Assert.Null(client.ClientSecret);
        await AssertCanListTools(await server.AccessTokenAsync(client: client));
    }

    [Theory]
    [InlineData("client_secret_basic")]
    [InlineData("client_secret_post")]
    public async Task ConfidentialClientWithTheClaudeAiCallbackCompletesTheFlow(string method)
    {
        var client = await server.RegisterAsync("confidential", SpikeServer.ClaudeCallback);
        Assert.StartsWith("dc_cs_", client.ClientSecret);
        var (code, verifier) = await server.CodeAsync(client);
        var (form, header) = Authenticate(method, client, client.ClientSecret!, SpikeServer.CodeExchange(client, code, verifier));

        var (status, body) = await server.TokenAsync(form, header);

        Assert.True(status == HttpStatusCode.OK, body.ToJsonString());
        await AssertCanListTools((string)body["access_token"]!);
    }

    [Theory]
    [InlineData("client_secret_basic", "wrong")]
    [InlineData("client_secret_post", "wrong")]
    [InlineData("client_secret_post", null)]
    public async Task ConfidentialClientWithoutItsSecretIsRejected(string method, string? secret)
    {
        var client = await server.RegisterAsync("confidential", SpikeServer.ClaudeCallback);
        var (code, verifier) = await server.CodeAsync(client);
        var (form, header) = Authenticate(method, client, secret, SpikeServer.CodeExchange(client, code, verifier));

        var (status, body) = await server.TokenAsync(form, header);

        // RFC 6749 §5.2 only mandates 401 when the client used the Authorization header.
        Assert.Contains(status, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
        Assert.Contains((string?)body["error"], new[] { "invalid_client", "invalid_request" });
        Assert.Null(body["access_token"]);
    }

    [Fact]
    public async Task LoopbackClientMayUseAnyPort()
    {
        var registered = await server.RegisterAsync("loopback", "http://127.0.0.1/callback", "http://localhost/callback");

        foreach (var host in new[] { "127.0.0.1", "localhost" })
        {
            var port = RandomNumberGenerator.GetInt32(20000, 60000);
            var client = registered with { RedirectUri = $"http://{host}:{port}/callback" };

            await AssertCanListTools(await server.AccessTokenAsync(client: client));
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1:5000/other")]
    [InlineData("http://192.168.1.10:5000/callback")]
    [InlineData("https://127.0.0.1:5000/callback")]
    public async Task LoopbackClientCannotChangeAnythingButThePort(string redirectUri)
    {
        var registered = await server.RegisterAsync("loopback", "http://127.0.0.1/callback");

        await AssertRedirectRefused(registered with { RedirectUri = redirectUri });
    }

    [Fact]
    public async Task PublicWebClientCannotChangeThePortOfItsRedirect()
    {
        var registered = await server.RegisterAsync("public", "https://app.example/callback");

        await AssertRedirectRefused(registered with { RedirectUri = "https://app.example:8443/callback" });
    }

    [Theory]
    [InlineData("confidential", "http://127.0.0.1/callback")]
    [InlineData("public", "http://app.example/callback")]
    [InlineData("loopback", "https://app.example/callback")]
    public async Task RegistrationValidatesTheRedirectOfEachType(string type, string redirectUri)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/spike/clients")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { type, name = "x", redirectUris = new[] { redirectUri } }),
        };
        request.Headers.Add("X-Spike-Password", server.Password);

        using var response = await server.Http().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RegistrationNeedsThePassword()
    {
        using var response = await server.Http().PostAsync("/spike/clients", new StringContent(
            """{"type":"public","name":"x","redirectUris":["https://app.example/callback"]}""",
            Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ConsentNeedsThePassword()
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");
        var parameters = SpikeServer.AuthorizationParameters(client, new string('a', 43), "dc.mcp", SpikeServer.Resource);
        parameters["consent"] = "allow";
        parameters["consent_password"] = "guess";

        using var response = await server.Http().PostAsync("/connect/authorize", new FormUrlEncodedContent(parameters));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("name=\"consent_password\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ClientIdMetadataDocumentClientCompletesTheFlow()
    {
        const string clientId = "https://client.example/oauth/metadata.json";
        server.Documents.Published[clientId] =
            new ClientMetadata(clientId, "Document client", ["http://127.0.0.1/callback"]);
        var client = new RegisteredClient(clientId, null, "http://127.0.0.1:41234/callback");

        await AssertCanListTools(await server.AccessTokenAsync(client: client));
    }

    [Fact]
    public async Task ClientIdMetadataDocumentMustNameItsOwnUrl()
    {
        const string clientId = "https://client.example/oauth/metadata.json";
        server.Documents.Published[clientId] =
            new ClientMetadata("https://evil.example/x", "Impostor", ["https://client.example/callback"]);

        await AssertRedirectRefused(new RegisteredClient(clientId, null, "https://client.example/callback"));
    }

    [Theory]
    [InlineData("https://127.0.0.1/metadata.json")]
    [InlineData("https://localhost/metadata.json")]
    [InlineData("https://10.0.0.5/metadata.json")]
    [InlineData("https://192.168.1.1/metadata.json")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/metadata.json")]
    [InlineData("https://[::ffff:192.168.1.1]/metadata.json")]
    [InlineData("http://example.com/metadata.json")]
    public async Task MetadataFetcherRefusesInternalAndPlainAddresses(string url)
    {
        var fetcher = new HttpClientMetadataFetcher();

        var failure = await Assert.ThrowsAsync<ClientMetadataRejectedException>(
            () => fetcher.FetchAsync(new Uri(url), CancellationToken.None));

        Assert.Contains("refused", failure.Message);
    }

    private async Task AssertCanListTools(string token)
    {
        await using var mcp = await server.McpClientAsync(token);
        Assert.Contains(await mcp.ListToolsAsync(), tool => tool.Name == "list_children");
    }

    private async Task AssertRedirectRefused(RegisteredClient client)
    {
        using var response = await server.AuthorizeAsync(
            SpikeServer.AuthorizationParameters(client, new string('a', 43), "dc.mcp", SpikeServer.Resource));

        // With an untrusted redirect URI the error must not be sent to it.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    private static (Dictionary<string, string>, AuthenticationHeaderValue?) Authenticate(
        string method, RegisteredClient client, string? secret, Dictionary<string, string> form)
    {
        if (method == "client_secret_post")
        {
            if (secret is not null)
            {
                form["client_secret"] = secret;
            }

            return (form, null);
        }

        form.Remove("client_id");
        var credentials = $"{Uri.EscapeDataString(client.ClientId)}:{Uri.EscapeDataString(secret!)}";
        return (form, new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(credentials))));
    }
}
