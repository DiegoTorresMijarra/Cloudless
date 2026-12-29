using System.Net.Http.Headers;
using System.Text;

namespace S2.Spike.Tests;

/// <summary>What the log tells about a real client, and what it must never tell.</summary>
public sealed class ObservationTests : IDisposable
{
    private const string Callback = "https://app.example/callback";

    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task LogShowsResourceCallbackAuthenticationMethodMrtrAndTasks()
    {
        var client = await server.RegisterAsync("confidential", Callback);
        var (code, verifier) = await server.CodeAsync(client, "dc.mcp dc.delete offline_access");
        var exchange = SpikeServer.CodeExchange(client, code, verifier);
        var basic = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{client.ClientId}:{client.ClientSecret}")));
        var (_, first) = await server.TokenAsync(exchange, basic);
        var (_, second) = await server.TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = client.ClientId,
            ["client_secret"] = client.ClientSecret!,
            ["refresh_token"] = (string)first["refresh_token"]!,
        });
        var access = (string)second["access_token"]!;
        await server.DeleteAsync(access, "node-2", capabilities: SpikeServer.Elicitation());
        var pending = SpikeServer.ToolJson(await server.DeleteAsync(access, "node-2"));
        await using var sdk = await server.McpClientAsync(access);
        await sdk.ListToolsAsync();

        AssertLogged("oauth authorize", $"client={client.ClientId}", $"redirect_uri={Callback}",
            $"resource={SpikeServer.Resource}");
        AssertLogged("oauth token", "grant=authorization_code", "auth=client_secret_basic",
            $"resource={SpikeServer.Resource}", "status=200");
        AssertLogged("oauth token", "grant=refresh_token", "auth=client_secret_post", "resource=(not sent)", "status=200");
        AssertLogged("mcp request", "method=tools/call", "protocol=2026-07-28", "elicitation=form", "mrtr=True", "tasks=False");
        AssertLogged("mcp request", "method=tools/list", "elicitation=none", "tasks=False");

        var log = string.Join('\n', server.Log);
        foreach (var secret in new[]
        {
            server.Password, client.ClientSecret!, code, verifier, access, (string)first["access_token"]!,
            (string)first["refresh_token"]!, (string)second["refresh_token"]!, (string)pending["confirmationToken"]!,
            basic.Parameter!,
        })
        {
            Assert.DoesNotContain(secret, log);
        }
    }

    [Fact]
    public async Task ClientTextCannotForgeLogLines()
    {
        var token = await server.AccessTokenAsync("dc.mcp");

        var (status, _) = await server.TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = "evil\nInformation oauth token status=200",
            ["refresh_token"] = "x",
            ["resource"] = "http://a\r\nb",
        });

        Assert.NotEqual(System.Net.HttpStatusCode.OK, status);
        Assert.DoesNotContain(server.Log, line => line.Contains("oauth token") && line.Contains('\n'));
        AssertLogged("oauth token", "client=evil Information oauth token status=200");
    }

    private void AssertLogged(params string[] parts) => Assert.True(
        server.Log.Any(line => parts.All(part => line.Contains(part, StringComparison.Ordinal))),
        $"no log line with [{string.Join(" | ", parts)}]");
}
