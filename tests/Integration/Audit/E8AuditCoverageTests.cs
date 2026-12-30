using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Approvals;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Mcp;
using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using World = DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>Issue 0298: what E8 leaves in the audit, and who can read it.</summary>
public sealed class E8AuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Address = "203.0.113.7";
    private const string Redirect = "https://cliente.example.org/cb";

    /// <summary>The Identity actions that existed before E8: a new constant must be listed here or written by a scenario.</summary>
    private static readonly string[] IdentityBeforeE8 =
    [
        IdentityAuditActions.SetupCompleted, IdentityAuditActions.LoginSucceeded, IdentityAuditActions.LoginFailed,
        IdentityAuditActions.UserLocked, IdentityAuditActions.UserUnlocked, IdentityAuditActions.PasswordChanged,
        IdentityAuditActions.PasswordResetIssued, IdentityAuditActions.UserCreated, IdentityAuditActions.InvitationIssued,
        IdentityAuditActions.InvitationAccepted, IdentityAuditActions.UserRoleChanged, IdentityAuditActions.UserDeactivated,
        IdentityAuditActions.UserReactivated, IdentityAuditActions.DeviceLinkCodeIssued, IdentityAuditActions.DeviceLinked,
        IdentityAuditActions.DeviceRelinked, IdentityAuditActions.DeviceRevoked, IdentityAuditActions.DeviceRelinkForced,
        IdentityAuditActions.SessionRevoked, IdentityAuditActions.SessionReuseDetected, IdentityAuditActions.SessionRevocationFailed,
        IdentityAuditActions.TokenIssued, IdentityAuditActions.TokenRevoked, IdentityAuditActions.OAuthClientUpdated,
        IdentityAuditActions.OAuthClientDisabled, IdentityAuditActions.AccessDenied, IdentityAuditActions.RecoveryUsed,
        IdentityAuditActions.SecurityNoticeAcknowledged, IdentityAuditActions.DeviceUnlinked,
    ];

    [Fact]
    public async Task The_whole_chain_of_a_call_approved_by_a_person_is_read_by_its_approvalId()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "secreto-carpeta", configure: FromAnAddress);
        var token = await TokenAsync(w.Mcp, w.Bearer, w.Root);
        await using var ai = await ClientAsync(w.Mcp, token.Secret);
        var asked = await ai.CallToolAsync("delete_node", Node(w.Folder));
        var approvalId = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(approvalId);

        var root = await LoginAsync(w.Mcp.Host, "root");
        var items = await AuditAsync(w.Mcp, root, $"approvalId={approvalId}");
        items.Reverse(); // the API answers newest first

        Assert.Equal(
            ["approvals.request.created", "mcp.tool.called", "approvals.request.approved", "storage.node.trashed", "approvals.request.executed"],
            items.Select(Action));
        var (created, called, approved, trashed, executed) = (items[0], items[1], items[2], items[3], items[4]);
        Assert.All(items, i => Assert.Equal(approvalId, i.GetProperty("details").GetProperty("data").GetProperty("approvalId").GetGuid()));
        Assert.All(items, i => Assert.Equal("Succeeded", i.GetProperty("outcome").GetString()));
        // Who asked is the Token; who approved, and in whose name it ran, is ana.
        Assert.Equal(("Token", token.Id), Principal(created));
        Assert.Equal(("Token", token.Id), Principal(called));
        Assert.Equal(("User", w.User), Principal(approved));
        Assert.Equal(("User", w.User), Principal(trashed));
        Assert.Equal(("User", w.User), Principal(executed));
        Assert.Equal("approval_requested", called.GetProperty("details").GetProperty("data").GetProperty("outcome").GetString());
        Assert.Equal(Address, called.GetProperty("sourceAddress").GetString());
        Assert.All(new[] { trashed, executed }, i => Assert.Equal(JsonValueKind.Null, i.GetProperty("sourceAddress").ValueKind));

        var everything = string.Join(" ", items.Select(i => i.GetRawText()));
        Assert.All(new[] { token.Secret, IdentityHttp.Password, "a.txt", "dc_rp_", "nodeId\":{" },
            secret => Assert.DoesNotContain(secret, everything));
        // The storage entry records the folder name since E3; the MCP and approval entries must not carry it.
        Assert.All(new[] { created, called, approved, executed },
            i => Assert.DoesNotContain("secreto-carpeta", i.GetRawText()));
    }

    [Fact]
    public async Task A_request_its_credential_cancels_is_read_by_its_approvalId()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var token = await TokenAsync(w.Mcp, w.Bearer, w.Root);
        await using var ai = await ClientAsync(w.Mcp, token.Secret);
        var asked = await ai.CallToolAsync("delete_node", Node(w.Folder));
        var approvalId = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await ai.CallToolAsync("cancel_approval", new Dictionary<string, object?> { ["approvalId"] = approvalId });

        var items = await AuditAsync(w.Mcp, await LoginAsync(w.Mcp.Host, "root"), $"approvalId={approvalId}");

        var request = items.Select(Action).Where(a => a.StartsWith("approvals.", StringComparison.Ordinal)).Reverse();
        Assert.Equal(["approvals.request.created", "approvals.request.cancelled"], request);
    }

    [Fact]
    public async Task An_admin_sees_only_the_calls_on_the_Spaces_it_manages()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var host = w.Mcp.Host;
        var root = await LoginAsync(host, "root");
        var admin = await SeedUserAsync(host, "admin1", IdentityRole.Admin);
        var bea = await SeedUserAsync(host, "bea", IdentityRole.User);
        var bearerOfBea = await LoginAsync(host, "bea");
        var casa = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{w.Root}", null, w.Bearer));
        var casaId = casa.GetProperty("spaceId").GetGuid();
        var other = await JsonAsync(await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Otra casa", ownerUserId = bea.Value }, root));
        var (otherId, otherRoot) = (other.GetProperty("id").GetGuid(), other.GetProperty("rootNodeId").GetGuid());
        var assigned = await SendAsync(host, HttpMethod.Put, $"/api/admin/admins/{admin.Value}/assignments/spaces/{casaId}", null, root);
        Assert.Equal(HttpStatusCode.NoContent, assigned.StatusCode);

        await using (var ai = await ClientAsync(w.Mcp, (await TokenAsync(w.Mcp, w.Bearer, w.Root)).Secret))
            await ai.CallToolAsync("delete_node", Node(w.Folder));
        await using (var ai = await ClientAsync(w.Mcp, (await TokenAsync(w.Mcp, bearerOfBea, otherRoot)).Secret))
            await ai.CallToolAsync("delete_node", Node(otherRoot));
        await RejectedCredentialAsync(w.Mcp);

        var everything = await AuditAsync(w.Mcp, root, "action=mcp.*");
        var seen = await AuditAsync(w.Mcp, await LoginAsync(host, "admin1"), "action=mcp.*");

        var onCasa = Assert.Single(seen);
        Assert.Equal((casaId, w.Folder), (onCasa.GetProperty("spaceId").GetGuid(), onCasa.GetProperty("nodeId").GetGuid()));
        Assert.Contains(everything, i => SpaceOf(i) == otherId);
        Assert.Contains(everything, i => Action(i) == "mcp.access.denied" && SpaceOf(i) is null);
        Assert.Empty(await AuditAsync(w.Mcp, await LoginAsync(host, "admin1"), $"action=mcp.*&spaceId={otherId}"));
    }

    [Fact]
    public async Task A_user_does_not_read_the_audit()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");

        var response = await SendAsync(w.Mcp.Host, HttpMethod.Get, "/api/admin/audit", null, w.Bearer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", (await JsonAsync(response)).GetProperty("code").GetString());
        var denial = Assert.Single(await AuditAsync(w.Mcp, await LoginAsync(w.Mcp.Host, "root"), "action=authorization.access.denied"));
        Assert.Equal(("User", w.User), Principal(denial));
        Assert.Equal("Denied", denial.GetProperty("outcome").GetString());
        Assert.Equal("audit.query", denial.GetProperty("details").GetProperty("data").GetProperty("operation").GetString());
    }

    [Fact]
    public async Task Every_audit_action_of_E8_is_written_by_a_real_scenario()
    {
        var written = new List<string>();
        written.AddRange(await McpAndIdentityScenarioAsync());
        written.AddRange(await ApprovalsScenarioAsync());
        written.AddRange(await ReauthenticationScenarioAsync());

        var mcp = Constants(typeof(McpAuditActions));
        var approvals = Constants(typeof(ApprovalsAuditActions));
        var identity = Constants(typeof(IdentityAuditActions)).Where(a => !IdentityBeforeE8.Contains(a)).ToList();

        Assert.Equal([], mcp.Concat(approvals).Concat(identity).Where(a => !written.Contains(a)).Order());
        // And the other way round: no action of these modules is written without its constant.
        var catalogued = mcp.Concat(approvals).ToHashSet();
        Assert.Equal([], written.Where(a => (a.StartsWith("mcp.") || a.StartsWith("approvals.")) && !catalogued.Contains(a))
            .ToHashSet().Order());
    }

    private static IEnumerable<string> Constants(Type catalog) =>
        catalog.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);

    private async Task<List<string>> McpAndIdentityScenarioAsync()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024",
            settings: new() { ["Mcp:RateLimit:RequestsPerMinute"] = "10" });
        var host = w.Mcp.Host;
        var root = await LoginAsync(host, "root");

        // MCP: a bad credential, a forged confirmation and too many requests.
        await RejectedCredentialAsync(w.Mcp);
        var token = await TokenAsync(w.Mcp, w.Bearer, w.Root);
        await using (var ai = await ClientAsync(w.Mcp, (await TokenAsync(w.Mcp, w.Bearer, w.Root, oob: false)).Secret))
        {
            await ai.CallToolAsync(new CallToolRequestParams
            {
                Name = "delete_node",
                Arguments = new Dictionary<string, JsonElement> { ["nodeId"] = JsonSerializer.SerializeToElement(w.Other) },
                RequestState = "forged",
                InputResponses = new Dictionary<string, InputResponse>
                {
                    ["confirm"] = InputResponse.FromElicitResult(new ElicitResult { Action = "accept" }),
                },
            });
        }

        // Identity: the Token and an OAuth client with its connection.
        var updated = await SendAsync(host, HttpMethod.Patch, $"/api/tokens/{token.Id}", new { requireOutOfBandApproval = false }, w.Bearer);
        Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync());

        await w.TrashAsync(w.Folder);
        await using (var ai = await ClientAsync(w.Mcp, (await TokenAsync(w.Mcp, w.Bearer, w.Root)).Secret))
        {
            var asked = await ai.CallToolAsync("purge_trash", Node(w.Folder));
            var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
            await w.ApproveAsync(id);
        }

        // A folder renamed between the request and its approval: the real execution fails.
        await using (var ai = await ClientAsync(w.Mcp, (await TokenAsync(w.Mcp, w.Bearer, w.Root)).Secret))
        {
            var asked = await ai.CallToolAsync("delete_node", Node(w.Other));
            var renamed = await SendAsync(host, HttpMethod.Patch, $"/api/nodes/{w.Other}", new { name = "Otra-2" }, w.Bearer);
            Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());
            await w.ApproveAsync(asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid());
        }

        await OAuthClientScenarioAsync(w, root);

        // Last: the limit of the Token stops the calls.
        await using (var ai = await ClientAsync(w.Mcp, token.Secret))
        {
            var limited = false;
            for (var i = 0; i < 15 && !limited; i++)
            {
                try
                {
                    await ai.CallToolAsync("delete_node", Node(Guid.NewGuid()));
                }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    limited = true;
                }
            }
            Assert.True(limited);
        }

        return await ActionsAsync(w.ConnectionString);
    }

    private static async Task OAuthClientScenarioAsync(World w, string root)
    {
        var host = w.Mcp.Host;
        var registered = await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", new
        {
            displayName = "Cliente", redirectUris = new[] { Redirect },
            allowedScopes = new[] { "openid", "offline_access", "dc.api" }, clientType = "confidential",
        }, root);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var client = await JsonAsync(registered);
        var (clientId, secret) = (client.GetProperty("clientId").GetString()!, client.GetProperty("clientSecret").GetString()!);

        var browser = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAttemptAsync(browser, "ana", IdentityHttp.Password)).StatusCode);
        var verifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        async Task<Uri> ConsentAsync(bool approve)
        {
            var authorize = await browser.GetAsync($"/connect/authorize?response_type=code&client_id={clientId}" +
                $"&redirect_uri={Uri.EscapeDataString(Redirect)}&scope={Uri.EscapeDataString("openid offline_access dc.api")}" +
                $"&state=st&code_challenge={challenge}&code_challenge_method=S256");
            var location = authorize.Headers.Location!.OriginalString;
            var requestId = System.Web.HttpUtility.ParseQueryString(location[location.IndexOf('?')..])["requestId"]!;
            var message = new HttpRequestMessage(HttpMethod.Post, "/api/auth/consent")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    requestId, approve, scopeNodeIds = new[] { w.Root }, scopeActions = new[] { "read" },
                }),
            };
            message.Headers.Add("X-DC-Antiforgery", "1");
            var response = await browser.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            return new Uri(JsonDocument.Parse(body).RootElement.GetProperty("redirectUri").GetString()!, UriKind.RelativeOrAbsolute);
        }

        await ConsentAsync(approve: false);
        var redirect = await ConsentAsync(approve: true);
        if (!redirect.ToString().StartsWith(Redirect, StringComparison.Ordinal))
            redirect = (await browser.GetAsync(redirect)).Headers.Location!;
        var code = System.Web.HttpUtility.ParseQueryString(redirect.Query)["code"]!;

        async Task<HttpResponseMessage> RedeemAsync(string clientSecret) =>
            await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["client_secret"] = clientSecret,
                ["redirect_uri"] = Redirect, ["code"] = code, ["code_verifier"] = verifier,
            }));

        Assert.Equal(HttpStatusCode.Unauthorized, (await RedeemAsync("not-the-secret")).StatusCode);
        var redeemed = await RedeemAsync(secret);
        Assert.True(redeemed.IsSuccessStatusCode, await redeemed.Content.ReadAsStringAsync());

        var connections = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/connections", null, w.Bearer));
        var grantId = Assert.Single(connections.EnumerateArray()).GetProperty("grantId").GetGuid();
        var change = new HttpRequestMessage(HttpMethod.Put, $"/api/me/connections/{grantId}")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { scopeNodeIds = new[] { w.Root }, scopeActions = new[] { "read", "write" } }),
        };
        change.Headers.Authorization = new("Bearer", w.Bearer);
        change.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var changed = await host.SecureClient().SendAsync(change);
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
        var revoked = await SendAsync(host, HttpMethod.Delete, $"/api/me/connections/{grantId}", null, w.Bearer);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        var rotated = await SendAsync(host, HttpMethod.Post, $"/api/admin/oauth-clients/{clientId}/secret", null, root);
        Assert.True(rotated.IsSuccessStatusCode, await rotated.Content.ReadAsStringAsync());
    }

    private async Task<List<string>> ApprovalsScenarioAsync()
    {
        var time = new AdjustableTime();
        await using var api = await ApprovalApiHost.StartAsync(fixture, time: time);
        var users = await DecisionEndpointTests.SeedAsync(api);

        var rejected = await api.RequestAsync(users.Ana, 1);
        await api.RejectAsync(rejected.Id, users.AnaBearer);
        var bySuperadmin = await api.RequestAsync(users.Ana, 2);
        await api.SendAsync(HttpMethod.Get, $"/api/approvals/{bySuperadmin.Id}", users.RootBearer);
        await api.SendAsync(HttpMethod.Get, $"/api/approvals/{bySuperadmin.Id}", users.LuisBearer);
        await api.RejectAsync(bySuperadmin.Id, users.RootBearer);

        await api.RequestAsync(users.Ana, 3); // its Token is unknown to Identity
        await Job<CancelInactiveCredentialsJobService>(api).RunOnceAsync(CancellationToken.None);

        var stale = await api.RequestAsync(users.Ana, 4);
        await using (var scope = api.Host.Factory.Services.CreateAsyncScope())
        {
            var request = await api.GetAsync(stale.Id);
            var decided = request.Approve(request.OwnerUserId, Guid.NewGuid(), Guid.CreateVersion7(), false,
                DateTimeOffset.UtcNow - TimeSpan.FromMinutes(11));
            Assert.True(await scope.ServiceProvider.GetRequiredService<IApprovalRepository>()
                .TryTransitionAsync(stale.Id, 1, decided, CancellationToken.None));
        }
        await Job<MarkInterruptedApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);

        await api.RequestAsync(users.Ana, 5);
        time.Offset = TimeSpan.FromMinutes(61);
        await Job<ExpireApprovalsJobService>(api).RunOnceAsync(CancellationToken.None);

        return await ActionsAsync(api.ConnectionString);
    }

    /// <summary>A sensitive approval: a wrong password, an invented proof and a real one.</summary>
    private async Task<List<string>> ReauthenticationScenarioAsync()
    {
        await using var api = await ApprovalApiHost.StartAsync(fixture);
        api.Probe.Sensitive = true;
        var users = await DecisionEndpointTests.SeedAsync(api);
        var id = (await api.RequestAsync(users.Ana)).Id;
        Task<HttpResponseMessage> ReauthenticateAsync(string password) => SendAsync(api.Host, HttpMethod.Post,
            "/api/auth/reauthenticate", new { password, purpose = "approval", targetId = id.ToString() }, users.AnaBearer);

        Assert.False((await ReauthenticateAsync("not the password")).IsSuccessStatusCode);
        Assert.False((await api.ApproveAsync(id, users.AnaBearer, reauthProof: "dc_rp_invented")).IsSuccessStatusCode);
        var proof = (await JsonAsync(await ReauthenticateAsync(IdentityHttp.Password))).GetProperty("reauthProof").GetString();
        Assert.True((await api.ApproveAsync(id, users.AnaBearer, reauthProof: proof)).IsSuccessStatusCode);

        return await ActionsAsync(api.ConnectionString);
    }

    private static T Job<T>(ApprovalApiHost api) where T : IHostedService =>
        Assert.Single(api.Host.Factory.Services.GetServices<IHostedService>().OfType<T>());

    private static async Task<List<string>> ActionsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "Action" FROM audit.audit_entries""", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var actions = new List<string>();
        while (await reader.ReadAsync())
            actions.Add(reader.GetString(0));
        return actions;
    }

    private static void FromAnAddress(IServiceCollection services) => services.AddTransient<IStartupFilter, FixedAddress>();

    /// <summary>TestServer has no remote address; without one, "audited without address" would hold for every entry.</summary>
    private sealed class FixedAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(Address);
                return following(context);
            });
            next(app);
        };
    }

    private static async Task<(Guid Id, string Secret)> TokenAsync(McpHost mcp, string bearer, Guid node, bool oob = true)
    {
        var issued = await SendAsync(mcp.Host, HttpMethod.Post, "/api/tokens", new
        {
            name = $"ia-{Guid.NewGuid():N}", kind = "ai", scopeNodeIds = new[] { node }, scopeActions = new[] { "read", "delete" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30), requireOutOfBandApproval = oob,
        }, bearer);
        Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
        var body = await JsonAsync(issued);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("token").GetString()!);
    }

    private static async Task<McpClient> ClientAsync(McpHost mcp, string secret)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
        }, mcp.Host.SecureClient());
        var options = new McpClientOptions();
        options.Handlers.ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" });
        return await McpClient.CreateAsync(transport, options);
    }

    private static async Task RejectedCredentialAsync(McpHost mcp)
    {
        var response = await SendAsync(mcp.Host, HttpMethod.Post, "/mcp", new { }, "not-a-credential");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<List<JsonElement>> AuditAsync(McpHost mcp, string bearer, string query)
    {
        var response = await SendAsync(mcp.Host, HttpMethod.Get, $"/api/admin/audit?limit=200&{query}", null, bearer);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return [.. JsonDocument.Parse(body).RootElement.GetProperty("items").EnumerateArray()];
    }

    private static Dictionary<string, object?> Node(Guid id) => new() { ["nodeId"] = id };

    private static string Action(JsonElement item) => item.GetProperty("action").GetString()!;

    private static (string, Guid) Principal(JsonElement item) =>
        (item.GetProperty("principal").GetProperty("type").GetString()!, item.GetProperty("principal").GetProperty("id").GetGuid());

    private static Guid? SpaceOf(JsonElement item) =>
        item.GetProperty("spaceId") is { ValueKind: JsonValueKind.String } space ? space.GetGuid() : null;
}
