using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using S2.McpServer;

namespace S2.Spike.Tests;

/// <summary>One spike server per test, with its own SQLite file, secrets and captured log.</summary>
public sealed class SpikeServer : WebApplicationFactory<Program>
{
    public const string BaseUrl = "http://localhost";
    public const string SecondBaseUrl = "http://nas.test";
    public const string Resource = BaseUrl + "/mcp";
    public const string ClaudeCallback = "https://claude.ai/api/mcp/auth_callback";

    private readonly string database = Path.Combine(Path.GetTempPath(), $"s2-{Guid.NewGuid():N}.db");

    public string Password { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public ConcurrentQueue<string> Log { get; } = new();

    public FakeMetadataFetcher Documents { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Spike:PublicUrls", $"{BaseUrl};{SecondBaseUrl}");
        builder.UseSetting("Spike:ConsentPassword", Password);
        builder.UseSetting("Spike:DatabasePath", database);
        builder.ConfigureLogging(logging => logging.AddProvider(new QueueLoggerProvider(Log)));
        builder.ConfigureTestServices(services => services.AddSingleton<IClientMetadataFetcher>(Documents));
    }

    public HttpClient Http(string baseUrl = BaseUrl) =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(baseUrl), AllowAutoRedirect = false });

    public async Task<RegisteredClient> RegisterAsync(string type, params string[] redirectUris)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/spike/clients")
        {
            Content = JsonContent.Create(new { type, name = $"test {type}", redirectUris }),
        };
        request.Headers.Add("X-Spike-Password", Password);
        using var response = await Http().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"registration: {(int)response.StatusCode} {body}");
        var json = JsonNode.Parse(body)!;
        return new RegisteredClient((string)json["clientId"]!, (string?)json["clientSecret"], redirectUris[0]);
    }

    /// <summary>Submits the consent form and returns the redirect of the authorization endpoint.</summary>
    public async Task<HttpResponseMessage> AuthorizeAsync(IReadOnlyDictionary<string, string> parameters)
    {
        var form = new Dictionary<string, string>(parameters) { ["consent_password"] = Password, ["consent"] = "allow" };
        return await Http().PostAsync("/connect/authorize", new FormUrlEncodedContent(form));
    }

    public static Dictionary<string, string> AuthorizationParameters(
        RegisteredClient client, string challenge, string scope, string? resource)
    {
        var parameters = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = client.ClientId,
            ["redirect_uri"] = client.RedirectUri,
            ["scope"] = scope,
            ["state"] = "xyz",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        };
        if (resource is not null)
        {
            parameters["resource"] = resource;
        }

        return parameters;
    }

    public async Task<(string Code, string Verifier)> CodeAsync(
        RegisteredClient client, string scope = "dc.mcp offline_access", string? resource = Resource)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var response = await AuthorizeAsync(AuthorizationParameters(client, challenge, scope, resource));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"authorize: {(int)response.StatusCode} {body}");
        var location = response.Headers.Location!;
        Assert.StartsWith(client.RedirectUri, location.ToString());
        var query = Query(location);
        Assert.True(query.ContainsKey("code"), $"authorize redirected without code: {location}");
        return (query["code"], verifier);
    }

    public async Task<(HttpStatusCode Status, JsonNode Body)> TokenAsync(
        Dictionary<string, string> form, AuthenticationHeaderValue? authorization = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Authorization = authorization;
        using var response = await Http().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(body.StartsWith('{'), $"token: {(int)response.StatusCode} {body}");
        return (response.StatusCode, JsonNode.Parse(body)!);
    }

    public static Dictionary<string, string> CodeExchange(
        RegisteredClient client, string code, string verifier, string? resource = Resource)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = client.ClientId,
            ["redirect_uri"] = client.RedirectUri,
            ["code"] = code,
            ["code_verifier"] = verifier,
        };
        if (resource is not null)
        {
            form["resource"] = resource;
        }

        return form;
    }

    /// <summary>Full code + PKCE S256 flow with a public client.</summary>
    public async Task<string> AccessTokenAsync(
        string scope = "dc.mcp", string resource = Resource, RegisteredClient? client = null)
    {
        client ??= await RegisterAsync("public", "https://app.example/callback");
        var (code, verifier) = await CodeAsync(client, scope, resource);
        var (status, body) = await TokenAsync(CodeExchange(client, code, verifier, resource));
        Assert.True(status == HttpStatusCode.OK, $"token: {body}");
        return (string)body["access_token"]!;
    }

    public async Task<McpClient> McpClientAsync(string accessToken)
    {
        var http = Http();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(Resource), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    /// <summary>A hand-written 2026-07-28 request, to observe the exact wire shapes.</summary>
    public async Task<(HttpResponseMessage Response, JsonNode? Message)> RpcAsync(
        string? accessToken, string method, JsonObject parameters, string? name = null)
    {
        parameters["_meta"] = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject
            {
                ["extensions"] = new JsonObject { ["io.modelcontextprotocol/tasks"] = new JsonObject() },
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString(),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", method);
        if (name is not null)
        {
            request.Headers.Add("Mcp-Name", name);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await Http().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var data = body.Split('\n').FirstOrDefault(line => line.StartsWith("data:", StringComparison.Ordinal));
        var json = data is null ? body : data["data:".Length..];
        return (response, json.TrimStart().StartsWith('{') ? JsonNode.Parse(json) : null);
    }

    public static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString((pair.ElementAtOrDefault(1) ?? "").Replace('+', ' ')));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static JsonNode JwtPayload(string token)
    {
        var parts = token.Split('.');
        Assert.True(parts.Length == 3, "the access token is not a readable JWT");
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
        return JsonSerializer.Deserialize<JsonNode>(Convert.FromBase64String(payload))!;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(database);
    }
}

public sealed record RegisteredClient(string ClientId, string? ClientSecret, string RedirectUri);

public sealed class FakeMetadataFetcher : IClientMetadataFetcher
{
    public Dictionary<string, ClientMetadata> Published { get; } = [];

    public Task<ClientMetadata> FetchAsync(Uri url, CancellationToken cancellationToken) =>
        Published.TryGetValue(url.ToString(), out var document)
            ? Task.FromResult(document)
            : throw new ClientMetadataRejectedException("not found");
}

internal sealed class QueueLoggerProvider(ConcurrentQueue<string> log) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new QueueLogger(categoryName, log);

    public void Dispose()
    {
    }

    private sealed class QueueLogger(string category, ConcurrentQueue<string> log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            log.Enqueue($"{logLevel} {category}: {formatter(state, exception)}");
    }
}
