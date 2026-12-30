using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeviceCloud.Agent.E2E;

/// <summary>The real REST API, used only to prepare data and to check what the server ended up with.</summary>
public sealed class Api
{
    private readonly HttpClient _http;

    private Api(string url) => _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri(url),
    };

    public Guid UserId { get; set; }

    public string UserName { get; set; } = "";

    /// <summary>The client with the Bearer of the Session, for requests that need their own headers.</summary>
    public HttpClient Http => _http;

    public static Api Anonymous(string url) => new(url);

    /// <summary>Password, Authorization Code with PKCE and token, as the PWA does.</summary>
    public static async Task<Api> LoginAsync(string url, string userName, string password)
    {
        var api = new Api(url);
        var login = await api._http.PostAsJsonAsync("/api/auth/login", new { userName, password });
        login.EnsureSuccessStatusCode();
        var cookie = string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var redirect = $"{url}/auth/callback";
        using var authorize = new HttpRequestMessage(HttpMethod.Get, "/connect/authorize?response_type=code&client_id=devicecloud-pwa"
            + $"&redirect_uri={Uri.EscapeDataString(redirect)}&scope={Uri.EscapeDataString("openid profile offline_access dc.api")}"
            + $"&state=st4te&nonce=n0nce&code_challenge={Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}&code_challenge_method=S256");
        authorize.Headers.Add("Cookie", cookie);
        var location = (await api._http.SendAsync(authorize)).Headers.Location!;
        var code = location.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("code=", StringComparison.Ordinal))[5..];

        var token = await api._http.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "devicecloud-pwa", ["code"] = Uri.UnescapeDataString(code),
            ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        }));
        var body = await ReadAsync(token);
        api._http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("access_token").GetString());
        return api;
    }

    public async Task<JsonElement> GetAsync(string path) => await ReadAsync(await _http.GetAsync(path));

    public async Task<JsonElement> PostAsync(string path, object? body = null) =>
        await ReadAsync(await _http.PostAsync(path, body is null ? null : JsonContent.Create(body)));

    public async Task<JsonElement> PutAsync(string path, object body) => await ReadAsync(await _http.PutAsJsonAsync(path, body));

    /// <summary>Path (with <c>/</c>) and SHA-256 of every file under a Node.</summary>
    public async Task<SortedDictionary<string, string>> TreeAsync(Guid node)
    {
        var tree = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await WalkAsync(node, "", tree);
        return tree;
    }

    public async Task<List<JsonElement>> ChildrenAsync(Guid node)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await GetAsync($"/api/nodes/{node}/children?limit=200" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"));
            items.AddRange(page.GetProperty("items").EnumerateArray());
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);
        return items;
    }

    private async Task WalkAsync(Guid node, string prefix, SortedDictionary<string, string> tree)
    {
        foreach (var child in await ChildrenAsync(node))
        {
            var path = prefix + child.GetProperty("name").GetString();
            var id = child.GetProperty("id").GetGuid();
            if (string.Equals(child.GetProperty("kind").GetString(), "folder", StringComparison.OrdinalIgnoreCase))
                await WalkAsync(id, path + "/", tree);
            else
                tree[path] = Convert.ToHexString(SHA256.HashData(await _http.GetByteArrayAsync($"/api/nodes/{id}/content")));
        }
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri!.AbsolutePath} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
