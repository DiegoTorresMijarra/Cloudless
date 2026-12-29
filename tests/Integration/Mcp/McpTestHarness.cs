using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>
/// Stands in for the MCP credential until issue 0265: a request with the test header is an authenticated principal and the
/// policy <c>McpCredential</c> accepts it. It only exists in the tests that call <see cref="Add"/>.
/// </summary>
internal static class McpTestHarness
{
    private const string Scheme = "McpTest";
    private const string Header = "X-Mcp-Test";
    private const string Accept = "application/json, text/event-stream";

    public static void Add(IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, Handler>(Scheme, _ => { });
        services.AddAuthorization(o => o.AddPolicy("McpCredential", p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()));
    }

    public static async Task<McpClient> ConnectAsync(OidcTestHost host)
    {
        var http = host.SecureClient();
        // A plain probe first: it says what /mcp answers when the SDK client would only say that it cannot connect.
        using var probe = await http.SendAsync(Request(HttpMethod.Post, ListTools));
        Xunit.Assert.Equal(HttpStatusCode.OK, probe.StatusCode);

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { [Header] = "1" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    public const string ListTools = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";

    public static HttpRequestMessage Request(HttpMethod method, string? body = null, bool principal = true)
    {
        var request = new HttpRequestMessage(method, "/mcp");
        request.Headers.TryAddWithoutValidation("Accept", Accept);
        if (principal) request.Headers.Add(Header, "1");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    private sealed class Handler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers.ContainsKey(Header)
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "mcp-test")], McpTestHarness.Scheme)), McpTestHarness.Scheme))
                : AuthenticateResult.NoResult());
    }
}
