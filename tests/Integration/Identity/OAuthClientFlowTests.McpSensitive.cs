using System.Net;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0291: no sensitive tool takes effect from the client the person connected, whatever its grant.</summary>
public sealed partial class OAuthClientFlowTests
{
    [Fact]
    public async Task An_OAuth_client_only_leaves_a_request_with_every_sensitive_tool()
    {
        await using var host = await StartAsync(settings: new() { ["Mcp:Enabled"] = "true" });
        var (admin, _, clientId) = await McpClientAsync(host);
        var ana = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "ana");

        async Task<JsonElement> OwnerAsync(HttpMethod method, string url, object? body)
        {
            var response = await SendAsync(host, method, url, body, method == HttpMethod.Post && url == "/api/spaces" ? admin : bearer);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await JsonAsync(response);
        }

        var root = (await OwnerAsync(HttpMethod.Post, "/api/spaces", new { name = "Casa", ownerUserId = ana.Value }))
            .GetProperty("rootNodeId").GetGuid();
        var device = Guid.NewGuid();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().AddAsync(Device.Link(new DeviceId(device), ana,
                "Portátil", DevicePlatform.Windows, new SessionId(device), DateTimeOffset.UtcNow), CancellationToken.None);
        }

        Dictionary<string, object?> Job() => new()
        {
            ["deviceId"] = device,
            ["name"] = "Documentos",
            ["targetFolderId"] = root,
            ["sources"] = new[] { new { name = "Documentos", clientPath = "C:\\Users\\ana\\Documents" } },
            ["schedule"] = new { kind = "interval", intervalMinutes = 1440, timeZone = "Europe/Madrid" },
        };

        var job = await OwnerAsync(HttpMethod.Post, "/api/backup/jobs", Job());
        var (jobId, revision) = (job.GetProperty("id").GetGuid(), job.GetProperty("revision").GetInt32());
        var agent = host.SecureClient();
        agent.DefaultRequestHeaders.Authorization = new("Bearer",
            await host.MintAsync("device", userId: ana.Value, deviceId: device, sessionId: device));
        agent.DefaultRequestHeaders.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        var opened = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(agent, "/api/backup/runs",
            new { jobId, trigger = "manual" });
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var runId = (await JsonAsync(opened)).GetProperty("id").GetGuid();

        // ana connects the client over OAuth with [Casa] [read, write, delete].
        using var browser = await SignedInAsync(host, "ana");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
        var accepted = await ScopedConsentAsync(browser, requestId, new[] { root }, ["read", "write", "delete"]);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var callback = (await browser.GetAsync((await JsonAsync(accepted)).GetProperty("redirectUri").GetString()!)).Headers.Location!;
        var tokens = await TokensAsync(await TokenAsync(host,
            With(CodeGrant(clientId, LoopbackRequest, Query(callback, "code")!, verifier), McpResource)));

        await using var ai = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {tokens.Access}" },
        }, host.SecureClient()));

        async Task<string[]> ModuleAuditAsync() =>
        [
            .. (await AuditAsync(host)).Select(a => a.Action)
                .Where(a => a.StartsWith("authorization.", StringComparison.Ordinal) || a.StartsWith("backup.", StringComparison.Ordinal)
                    || a.StartsWith("identity.token", StringComparison.Ordinal) || a.StartsWith("identity.user", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal),
        ];

        async Task<string> StateAsync() => string.Join("\n",
            (await OwnerAsync(HttpMethod.Get, $"/api/nodes/{root}/acl", null)).GetRawText(),
            (await OwnerAsync(HttpMethod.Get, "/api/tokens", null)).GetRawText(),
            (await OwnerAsync(HttpMethod.Get, "/api/admin/users", null)).GetRawText(),
            (await OwnerAsync(HttpMethod.Get, $"/api/backup/jobs?deviceId={device}", null)).GetRawText(),
            (await OwnerAsync(HttpMethod.Get, $"/api/backup/runs/{runId}", null)).GetProperty("state").GetString());

        var auditBefore = await ModuleAuditAsync();
        var stateBefore = await StateAsync();

        var calls = new (string Tool, Dictionary<string, object?> Arguments)[]
        {
            ("set_acl", new() { ["nodeId"] = root, ["principal"] = new { type = "user", name = "diego" }, ["allow"] = new[] { "read" } }),
            ("issue_token", new()
            {
                ["name"] = "otro", ["kind"] = "ai", ["scopeNodeIds"] = new[] { root }, ["scopeActions"] = new[] { "read" },
                ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(10),
            }),
            ("manage_user", new() { ["operation"] = "create", ["userName"] = "nuevo", ["displayName"] = "Nuevo" }),
            ("create_backup_job", Job()),
            ("update_backup_job", new() { ["jobId"] = jobId, ["revision"] = revision, ["name"] = "Otro" }),
            ("delete_backup_job", new() { ["jobId"] = jobId }),
            ("cancel_backup_run", new() { ["runId"] = runId }),
        };

        foreach (var (tool, arguments) in calls)
        {
            var result = await ai.CallToolAsync(tool, arguments);
            var content = result.StructuredContent?.GetRawText() ?? "";
            Assert.True(content.Contains("\"approval_required\"", StringComparison.Ordinal), $"{tool}: {content}");
        }

        Assert.Equal(auditBefore, await ModuleAuditAsync());
        Assert.Equal(stateBefore, await StateAsync());
    }
}
