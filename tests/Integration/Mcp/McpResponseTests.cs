using System.ComponentModel;
using System.Net;
using System.Text.Json;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Contracts.GlobalRole;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0268 with a tool that only exists here, real Nodes and, since issue 0265, a real ai Token of ana.</summary>
public sealed class McpResponseTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Secret = "secreto-del-argumento";

    [Fact]
    public async Task A_node_without_read_answers_byte_for_byte_like_one_that_does_not_exist()
    {
        await using var w = await WorldAsync();

        var hidden = await w.CallAsync("probe_delete", new() { ["nodeId"] = w.LuisRoot });
        var missing = await w.CallAsync("probe_delete", new() { ["nodeId"] = Guid.NewGuid() });

        Assert.Equal("node_not_found", Code(hidden));
        Assert.Equal(Bytes(missing), Bytes(hidden));
    }

    [Fact]
    public async Task A_node_with_read_and_without_the_action_answers_node_action_denied()
    {
        await using var w = await WorldAsync();

        Assert.Equal("node_action_denied", Code(await w.CallAsync("probe_delete", new() { ["nodeId"] = w.AnaRoot })));
    }

    [Fact]
    public async Task With_a_real_credential_no_tool_of_the_catalogue_runs_anything_yet()
    {
        await using var w = await WorldAsync();

        var tools = (await w.Client.ListToolsAsync()).Where(t => !t.Name.StartsWith("probe_", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(tools);
        foreach (var tool in tools.Where(t => t.Name is not ("list_roots" or "storage_usage" or "backup_status"))) // implemented, no arguments needed
            Assert.Contains(Code(await w.CallAsync(tool.Name, [])), (string[])["not_implemented", "invalid_arguments", "node_not_found"]);
    }

    [Theory]
    [InlineData("""{"nodeId":"no-es-un-uuid"}""", "nodeId")]
    [InlineData("""{}""", "nodeId")]
    [InlineData("""{"nodeId":null}""", "nodeId")]
    [InlineData("""{"nodeId":"7b0f4a53-4d2e-4f7e-9d0c-1d2c3b4a5f60","mode":"secreto-del-argumento"}""", "mode")]
    [InlineData("""{"nodeId":"7b0f4a53-4d2e-4f7e-9d0c-1d2c3b4a5f60","mode":7}""", "mode")]
    public async Task Arguments_outside_the_schema_answer_invalid_arguments_by_field(string arguments, string field)
    {
        await using var w = await WorldAsync();

        var result = await w.CallAsync("probe_delete",
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!.ToDictionary(a => a.Key, a => (object?)a.Value));

        Assert.Equal((true, "invalid_arguments"), (result.IsError == true, Code(result)));
        Assert.Equal([field], result.StructuredContent!.Value.GetProperty("details").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain("secreto", Bytes(result));
        Assert.DoesNotContain("no-es-un-uuid", Bytes(result));
    }

    [Fact]
    public async Task An_internal_failure_has_no_details_and_the_log_has_the_trace_id()
    {
        await using var w = await WorldAsync();

        var result = await w.CallAsync("probe_throw", new() { ["text"] = Secret });

        Assert.Equal("internal_error", Code(result));
        Assert.DoesNotContain(Secret, Bytes(result));
        Assert.DoesNotContain("InvalidOperation", Bytes(result));
        var line = Assert.Single(w.Logs.Lines, l => l.Contains("probe_throw") && l.Contains("TraceId"));
        Assert.Matches("TraceId [0-9a-f]{32}", line);
        Assert.DoesNotContain(w.Logs.Lines, l => l.Contains(Secret));
    }

    [Fact]
    public async Task A_busy_authorization_is_retryable()
    {
        await using var w = await WorldAsync();

        var result = await w.CallAsync("probe_busy", []);

        Assert.Equal(("authorization_busy", 2),
            (Code(result), result.StructuredContent!.Value.TryGetProperty("retryAfterSeconds", out var s) ? s.GetInt32() : 0));
    }

    [Theory]
    [InlineData(false, "node_action_denied", 4)]
    [InlineData(true, "node_not_found", null)]
    public async Task The_data_of_a_refusal_keeps_its_types_and_goes_only_about_what_can_be_read(bool unreadable, string code, int? size)
    {
        await using var w = await WorldAsync();

        var result = await w.CallAsync("probe_refusal", new() { ["nodeId"] = unreadable ? w.LuisRoot : w.AnaRoot });

        var content = result.StructuredContent!.Value;
        var details = content.TryGetProperty("details", out var found) && found.ValueKind == JsonValueKind.Object ? found : (JsonElement?)null;
        Assert.Equal((code, size), (Code(result), details?.GetProperty("size").GetInt32()));
    }

    private static string? Code(CallToolResult result) =>
        result.StructuredContent is { } content && content.TryGetProperty("code", out var code) ? code.GetString() : null;

    private static string Bytes(CallToolResult result) => JsonSerializer.Serialize(result);

    private sealed record World(McpHost Mcp, McpClient Client, Guid AnaRoot, Guid LuisRoot, Captured Logs) : IAsyncDisposable
    {
        public async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> arguments) =>
            await Client.CallToolAsync(tool, arguments);

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await Mcp.DisposeAsync();
        }
    }

    private async Task<World> WorldAsync()
    {
        var logs = new Captured();
        var mcp = await McpHost.StartAsync(fixture, harness: false, configure: services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddMcpServer().WithTools<ProbeTools>();
        });

        await SeedUserAsync(mcp.Host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(mcp.Host, "ana", IdentityRole.User);
        var luis = await SeedUserAsync(mcp.Host, "luis", IdentityRole.User);
        var root = await LoginAsync(mcp.Host, "root");
        async Task<Guid> SpaceAsync(string name, Guid owner)
        {
            var created = await SendAsync(mcp.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, root);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            return (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        }

        var anaRoot = await SpaceAsync("Ana", ana.Value);
        var luisRoot = await SpaceAsync("Luis", luis.Value);
        // A Token of ana that may only read her Space.
        var issued = await SendAsync(mcp.Host, HttpMethod.Post, "/api/tokens",
            new { name = "ia", kind = "ai", scopeNodeIds = new[] { anaRoot }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(30) },
            await LoginAsync(mcp.Host, "ana"));
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var secret = (await JsonAsync(issued)).GetProperty("token").GetString()!;
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
        }, mcp.Host.SecureClient());
        return new World(mcp, await McpClient.CreateAsync(transport), anaRoot, luisRoot, logs);
    }


    public enum ProbeMode { Soft, Hard }

    [McpServerToolType]
    public sealed class ProbeTools(IAuthorizationService authorization, ICurrentPrincipalAccessor principal)
    {
        [McpServerTool(Name = "probe_delete"), Description("Prueba.")]
        public async Task<CallToolResult> Delete(Guid nodeId, ProbeMode mode = ProbeMode.Soft, CancellationToken ct = default) =>
            await authorization.AuthorizeAsync(principal.Current!, NodeActions.Delete, nodeId, ct) is AuthorizationDecision.Denied
                ? await ToolResults.ErrorAsync("node_action_denied", authorization, principal.Current!, ct, nodeId)
                : ToolResults.Ok(new { nodeId, mode });

        [McpServerTool(Name = "probe_refusal"), Description("Prueba.")]
        public Task<CallToolResult> Refusal(Guid nodeId, CancellationToken ct = default) =>
            ToolResults.RefusalAsync("node_action_denied", new Dictionary<string, object?> { ["size"] = 4L }, "node_not_found",
                authorization, principal.Current!, ct, nodeId);

        [McpServerTool(Name = "probe_throw"), Description("Prueba.")]
        public CallToolResult Throw(string text) => throw new InvalidOperationException($"boom with {text}");

        [McpServerTool(Name = "probe_busy"), Description("Prueba.")]
        public CallToolResult Busy() => throw new AuthorizationBusyException("busy", retryAfter: TimeSpan.FromSeconds(2));
    }

    public sealed class Captured : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue(formatter(state, exception) + " " + exception);

        public void Dispose()
        {
        }
    }
}
