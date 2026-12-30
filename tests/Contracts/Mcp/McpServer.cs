using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Agent.E2E;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Contract.Tests.Mcp;

using Api = DeviceCloud.Agent.E2E.Api;

/// <summary>The real server for the whole MCP contract suite (issue 0295). Every test uses its own users.</summary>
public sealed class McpServer : IAsyncLifetime
{
    public const string Collection = "mcp-server";

    public static readonly string[] AllActions =
        ["read", "write", "delete", "restore", "move", "history", "backup.manage"];

    private ServerStack? _stack;
    private string? _clientId;

    public string Url => _stack!.Url;

    public Api Root => _stack!.Root;

    public Task<Api> CreateUserAsync(string prefix) => _stack!.CreateUserAsync(prefix);

    public async Task InitializeAsync() => _stack = await StartAsync();

    public async Task DisposeAsync()
    {
        if (_stack is not null) await _stack.DisposeAsync();
    }

    /// <summary>With rate limits out of the way: the suite calls much faster than a person or an AI.</summary>
    public static Task<ServerStack> StartAsync(params (string Name, string Value)[] settings)
    {
        var all = new Dictionary<string, string>
        {
            ["Mcp__RateLimit__RequestsPerMinute"] = "1000",
            ["Mcp__RateLimit__RequestsPerMinutePerUser"] = "5000",
            ["Mcp__RateLimit__ExpensiveCallsPerMinute"] = "200",
            ["Mcp__RateLimit__UnauthorizedPerMinutePerAddress"] = "1000",
        };
        foreach (var (name, value) in settings)
            all[name] = value;
        return ServerStack.StartAsync("devicecloud-server:mcp-contract", all);
    }

    public static async Task<Guid> PersonalRootAsync(Api user)
    {
        var spaces = await user.GetAsync("/api/spaces");
        var items = spaces.ValueKind == JsonValueKind.Array ? spaces : spaces.GetProperty("items");
        return items.EnumerateArray()
            .Single(s => s.GetProperty("ownerUserId").GetGuid() == user.UserId
                && string.Equals(s.GetProperty("kind").GetString(), "personal", StringComparison.OrdinalIgnoreCase))
            .GetProperty("rootNodeId").GetGuid();
    }

    public static async Task<Guid> FolderAsync(Api user, Guid parent, string name) =>
        (await user.PostAsync($"/api/nodes/{parent}/folders", new { name })).GetProperty("id").GetGuid();

    public static async Task<List<string>> NamesAsync(Api user, Guid folder) =>
        (await user.ChildrenAsync(folder)).Select(c => c.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToList();

    public static async Task<(string Id, string Secret)> TokenAsync(Api user, Guid[] scope, bool? oob = null, string[]? actions = null)
    {
        var issued = await user.PostAsync("/api/tokens", new
        {
            name = $"ia-{Guid.NewGuid():N}", kind = "ai", scopeNodeIds = scope, scopeActions = actions ?? AllActions,
            expiresAt = DateTimeOffset.UtcNow.AddDays(30), requireOutOfBandApproval = oob,
        });
        return (issued.GetProperty("id").ToString(), issued.GetProperty("token").GetString()!);
    }

    /// <summary>The C# SDK client with a Token.</summary>
    public async Task<McpSession> WithTokenAsync(Api user, Guid scope, bool? oob = null, string[]? actions = null,
        bool mrtr = false, bool confirm = true, string? url = null)
    {
        var (_, secret) = await TokenAsync(user, [scope], oob, actions);
        return await McpSession.ConnectAsync(url ?? Url, t => t.AdditionalHeaders = Bearer(secret), mrtr, confirm);
    }

    /// <summary>The C# SDK client with OAuth: discovery, PKCE and token are the SDK's; the person consents over HTTP.</summary>
    public async Task<McpSession> WithOAuthAsync(Api user, Guid scope, bool? oob = null, string[]? actions = null,
        bool mrtr = false, bool confirm = true, string? clientId = null)
    {
        var oauth = await OAuthAsync(user, scope, oob, actions ?? AllActions, clientId ?? (_clientId ??= await RegisterClientAsync()));
        return await McpSession.ConnectAsync(Url, t => t.OAuth = oauth, mrtr, confirm);
    }

    public async Task<string> RegisterClientAsync()
    {
        var created = await Root.PostAsync("/api/admin/oauth-clients", new
        {
            displayName = $"sdk-{Guid.NewGuid():N}", redirectUris = new[] { "http://127.0.0.1/callback" },
            allowedScopes = new[] { "dc.mcp", "offline_access" },
        });
        return created.GetProperty("clientId").GetString()!;
    }

    private async Task<ClientOAuthOptions> OAuthAsync(Api user, Guid scope, bool? oob, string[] actions, string clientId) => new()
    {
        ClientId = clientId,
        RedirectUri = new Uri("http://127.0.0.1:53682/callback"),
        Scopes = ["dc.mcp", "offline_access"],
        AuthorizationCallbackHandler = await ConsentAsync(user, scope, oob, actions),
    };

    private async Task<Func<AuthorizationCallbackContext, CancellationToken, Task<AuthorizationResult?>>> ConsentAsync(
        Api user, Guid scope, bool? oob, string[] actions)
    {
        var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(Url) };
        var login = await browser.PostAsJsonAsync("/api/auth/login", new { userName = user.UserName, password = ServerStack.Password });
        login.EnsureSuccessStatusCode();
        browser.DefaultRequestHeaders.Add("Cookie", string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));

        return async (context, ct) =>
        {
            var consent = await RedirectAsync(browser, context.AuthorizationUri.ToString(), ct);
            var request = Query(consent)["requestId"];
            using var answer = new HttpRequestMessage(HttpMethod.Post, "/api/auth/consent")
            {
                Content = JsonContent.Create(new
                {
                    requestId = request, approve = true, scopeNodeIds = new[] { scope }, scopeActions = actions,
                    requireOutOfBandApproval = oob,
                }),
            };
            answer.Headers.Add("X-DC-Antiforgery", "1");
            var approved = await browser.SendAsync(answer, ct);
            var body = await approved.Content.ReadAsStringAsync(ct);
            Assert.True(approved.IsSuccessStatusCode, body);
            var back = await RedirectAsync(browser, JsonDocument.Parse(body).RootElement.GetProperty("redirectUri").GetString()!, ct);
            var query = Query(back);
            return new AuthorizationResult { Code = query["code"], State = query.GetValueOrDefault("state"), Iss = query.GetValueOrDefault("iss") };
        };
    }

    private static async Task<Uri> RedirectAsync(HttpClient browser, string address, CancellationToken ct)
    {
        var response = await browser.GetAsync(address, ct);
        Assert.True(response.Headers.Location is not null, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
        return new Uri(browser.BaseAddress!, response.Headers.Location!);
    }

    private static Dictionary<string, string> Query(Uri address) => address.Query.TrimStart('?').Split('&')
        .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    public static Dictionary<string, string> Bearer(string secret) => new() { ["Authorization"] = $"Bearer {secret}" };
}

[CollectionDefinition(McpServer.Collection)]
public sealed class McpServerGroup : ICollectionFixture<McpServer>;

/// <summary>An SDK client, the questions it has been asked and the requests it has sent.</summary>
public sealed class McpSession : IAsyncDisposable
{
    private readonly Recorder _recorder = new();

    public McpClient Client { get; private set; } = null!;

    public List<string> Asked { get; } = [];

    public static async Task<McpSession> ConnectAsync(string url, Action<HttpClientTransportOptions> credential, bool mrtr, bool confirm)
    {
        var session = new McpSession();
        var transport = new HttpClientTransportOptions { Endpoint = new Uri($"{url}/mcp"), TransportMode = HttpTransportMode.StreamableHttp };
        credential(transport);
        var options = new McpClientOptions();
        if (mrtr)
        {
            options.Handlers.ElicitationHandler = (parameters, _) =>
            {
                session.Asked.Add(parameters!.Message);
                return ValueTask.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["confirm"] = JsonSerializer.SerializeToElement(confirm) },
                });
            };
        }

        session.Client = await McpClient.CreateAsync(
            new HttpClientTransport(transport, new HttpClient(session._recorder)), options);
        return session;
    }

    public Task<CallToolResult> CallAsync(string tool, object? arguments = null) =>
        Client.CallToolAsync(tool, Arguments(arguments).ToDictionary(a => a.Key, a => (object?)a.Value)).AsTask();

    /// <summary>The structured content of a call that must succeed.</summary>
    public async Task<JsonElement> OkAsync(string tool, object? arguments = null)
    {
        var result = await CallAsync(tool, arguments);
        Assert.True(result.IsError != true, $"{tool}: {result.StructuredContent}");
        return result.StructuredContent!.Value;
    }

    public static Dictionary<string, JsonElement> Arguments(object? arguments) => arguments is null
        ? []
        : JsonSerializer.SerializeToElement(arguments, JsonSerializerOptions.Web).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);

    /// <summary>Sends again, byte for byte, the last <c>tools/call</c> of the client.</summary>
    public async Task<string> ReplayLastCallAsync()
    {
        var (address, headers, body) = _recorder.Last!.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(body) };
        foreach (var (name, values) in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(name, values))
                request.Content.Headers.TryAddWithoutValidation(name, values);
        }

        using var http = new HttpClient();
        var response = await http.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    public async ValueTask DisposeAsync() => await Client.DisposeAsync();

    private sealed class Recorder() : DelegatingHandler(new HttpClientHandler())
    {
        public (Uri, List<KeyValuePair<string, IEnumerable<string>>>, byte[])? Last { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null && request.Headers.TryGetValues("Mcp-Method", out var method) && method.Contains("tools/call"))
            {
                var body = await request.Content.ReadAsByteArrayAsync(ct);
                Last = (request.RequestUri!, [.. request.Headers, .. request.Content.Headers.Where(h => h.Key == "Content-Type")], body);
            }

            return await base.SendAsync(request, ct);
        }
    }
}
