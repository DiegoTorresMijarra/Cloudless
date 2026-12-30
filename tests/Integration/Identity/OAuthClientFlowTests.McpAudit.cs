using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0267: every tools/call leaves one <c>mcp.tool.called</c>. The real tools are still stubs, so what a use case does
/// (audit something of its own, deny, ask for an approval) is played by probe tools.
/// </summary>
public sealed partial class OAuthClientFlowTests
{
    private const string Called = "mcp.tool.called";

    [McpServerToolType]
    private sealed class AuditedTools
    {
        [McpServerTool(Name = "audited_probe")]
        public async Task<CallToolResult> Audited(IAuditLog audit, Guid nodeId, bool deny = false)
        {
            await audit.RecordAsync(new AuditRecord(DateTimeOffset.UtcNow, AuditPrincipal.System,
                LateAction, AuditOutcome.Succeeded, nodeId, null, new Dictionary<string, string>(), null), CancellationToken.None);
            return deny
                ? new CallToolResult { IsError = true, StructuredContent = JsonSerializer.SerializeToElement(new { code = "node_action_denied" }) }
                : new CallToolResult { StructuredContent = JsonSerializer.SerializeToElement(new { done = true }) };
        }

        [McpServerTool(Name = "status_probe")]
        public CallToolResult Status(string status, Guid approvalId) =>
            new() { StructuredContent = JsonSerializer.SerializeToElement(new { status, approvalId }) };

        [McpServerTool(Name = "boom_probe")]
        public string Boom(string text) => throw new InvalidOperationException("boom " + text);
    }

    private sealed class AllLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public string Text => string.Join('\n', _lines);
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                _lines.Enqueue(formatter(state, exception) + exception);
        }
        public void Dispose() { }
    }

    private Task<OidcTestHost> StartAuditAsync(AllLogs? logs = null) =>
        StartAsync(clock: new ManualClock(), logs: logs, configure: s => s.AddMcpServer().WithTools<AuditedTools>());

    private static async Task<List<(AuditEntry Entry, Dictionary<string, string> Data)>> EntriesAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync();
        return [.. entries.Select(e => (e, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!)))];
    }

    [Fact]
    public async Task A_call_of_an_AI_Token_is_audited_with_its_node_and_the_hash_of_its_arguments()
    {
        await using var host = await StartAuditAsync();
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));
        var node = Guid.NewGuid();

        await CallAsync(client, "get_node", new() { ["nodeId"] = node });

        var (entry, data) = Assert.Single(await EntriesAsync(host, Called));
        Assert.Equal("Token", entry.PrincipalType);
        Assert.Equal(node, entry.NodeId);
        Assert.Equal(("get_node", "failed", "not_implemented"), (data["tool"], data["outcome"], data["code"]));
        Assert.Equal(entry.PrincipalId.ToString(), data["tokenId"]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($$"""{"nodeId":"{{node}}"}"""))), data["paramsHash"]);
        Assert.True(long.Parse(data["durationMs"]) >= 0);
        Assert.False(data.ContainsKey("client"));
    }

    [Theory]
    [InlineData(false, "succeeded", "Succeeded", null)]
    [InlineData(true, "denied", "Denied", "node_action_denied")]
    public async Task What_the_tool_audits_shares_the_mcpCallId_of_its_call(bool deny, string outcome, string recorded, string? code)
    {
        await using var host = await StartAuditAsync();
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        await CallAsync(client, "audited_probe", new() { ["nodeId"] = Guid.NewGuid(), ["deny"] = deny });

        var (entry, data) = Assert.Single(await EntriesAsync(host, Called));
        Assert.Equal((outcome, recorded), (data["outcome"], entry.Outcome));
        Assert.Equal(code, data.GetValueOrDefault("code"));
        Assert.Equal(7, Guid.Parse(data["mcpCallId"]).Version);
        Assert.Equal(data["mcpCallId"], Assert.Single(await EntriesAsync(host, LateAction)).Data["mcpCallId"]);
    }

    [Fact]
    public async Task The_call_of_an_OAuthClient_carries_the_client_to_what_it_changes()
    {
        await using var host = await StartAuditAsync();
        var (_, browser, clientId) = await McpClientAsync(host);
        using var disposing = browser;
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        var access = (await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), McpResource)))).Access;
        await using var client = await ConnectAsync(host, access);

        await CallAsync(client, "audited_probe", new() { ["nodeId"] = Guid.NewGuid() });

        var (entry, data) = Assert.Single(await EntriesAsync(host, Called));
        Assert.Equal("User", entry.PrincipalType);
        Assert.Equal(clientId, data["client"]);
        Assert.True(Guid.TryParse(data["sessionId"], out _));
        var change = Assert.Single(await EntriesAsync(host, LateAction)).Data;
        Assert.Equal((clientId, data["mcpCallId"]), (change["client"], change["mcpCallId"]));
    }

    [Theory]
    [InlineData("approval_required", "approval_requested")]
    [InlineData("cancelled_by_user", "cancelled_by_user")]
    public async Task The_outcome_follows_the_status_of_the_result(string status, string outcome)
    {
        await using var host = await StartAuditAsync();
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));
        var approval = Guid.NewGuid();

        await CallAsync(client, "status_probe", new() { ["status"] = status, ["approvalId"] = approval });

        var data = Assert.Single(await EntriesAsync(host, Called)).Data;
        Assert.Equal((outcome, approval.ToString()), (data["outcome"], data["approvalId"]));
    }

    [Fact]
    public async Task No_argument_reaches_the_audit_or_the_logs()
    {
        const string secret = "TOP-SECRET-CONTENT-93";
        var logs = new AllLogs();
        await using var host = await StartAuditAsync(logs);
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        await CallAsync(client, "write_file", new() { ["parentId"] = Guid.NewGuid(), ["name"] = secret + ".txt", ["content"] = secret });
        await CallAsync(client, "boom_probe", new() { ["text"] = secret });

        Assert.Equal(["failed", "failed"], (await EntriesAsync(host, Called)).Select(e => e.Data["outcome"]));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(all, e => e.DetailsJson.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(secret, logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_rejected_by_a_limit_leaves_only_the_limit_entry()
    {
        await using var host = await StartAsync(clock: new ManualClock(), settings: new() { ["Mcp:RateLimit:ExpensiveCallsPerMinute"] = "1" });
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        await CallAsync(client, "search_files", Search());
        Assert.Equal("rate_limited", (await CallAsync(client, "search_files", Search())).Code);

        Assert.Single(await EntriesAsync(host, Called));
        Assert.Single(await EntriesAsync(host, "mcp.rate_limited"));
    }

    [Fact]
    public async Task A_call_the_client_saw_time_out_is_audited_once_with_its_real_end()
    {
        var (clock, gate, probe) = (new ManualClock(), new ToolGate(), new CommitProbe());
        await using var host = await StartCommitAsync(clock, gate, probe);
        var token = await AiTokenAsync(host, await DiegoAsync(host));

        var pending = McpAsync(host, [$"Bearer {token}"], content: CommitCall());
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(61));
        (await pending).Dispose();
        Assert.Empty(await EntriesAsync(host, Called)); // it has not ended
        await AssertLateAuditAsync(host, gate, probe);

        var waited = System.Diagnostics.Stopwatch.StartNew();
        while ((await EntriesAsync(host, Called)).Count == 0 && waited.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20); // written after the tool returns, in the background
        var data = Assert.Single(await EntriesAsync(host, Called)).Data;
        Assert.Equal(("succeeded", "timeout"), (data["outcome"], data["code"]));
        Assert.Equal(data["mcpCallId"], Assert.Single(await EntriesAsync(host, LateAction)).Data["mcpCallId"]);
    }
}
