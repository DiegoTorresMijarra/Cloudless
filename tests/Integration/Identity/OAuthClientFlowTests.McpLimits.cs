using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0266: the limits of /mcp. The clock of the Host is moved by hand, nothing waits for real time.</summary>
public sealed partial class OAuthClientFlowTests
{
    /// <summary>A clock that only moves when the test says, timers included.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by)
        {
            _now += by;
            List<ManualTimer> due;
            lock (_timers) due = [.. _timers.Where(t => t.Due <= _now)];
            foreach (var timer in due) timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_timers) _timers.Add(timer);
            return timer;
        }

        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; private set; } = DateTimeOffset.MaxValue;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : clock._now + dueTime;
                return true;
            }

            public void Fire()
            {
                Due = DateTimeOffset.MaxValue;
                callback(state);
            }

            public void Dispose()
            {
                lock (clock._timers) clock._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
        }
    }

    /// <summary>What the slow tools wait on.</summary>
    private sealed class ToolGate
    {
        public TaskCompletionSource Entered { get; private set; } = New();
        public TaskCompletionSource Release { get; } = New();
        public TaskCompletionSource Cancelled { get; } = New();

        public void Rearm() => Entered = New();

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [McpServerToolType]
    private sealed class SlowTools(ToolGate gate)
    {
        [McpServerTool(Name = "slow_probe")]
        public async Task<string> Slow(CancellationToken ct)
        {
            gate.Entered.TrySetResult();
            try
            {
                await gate.Release.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                gate.Cancelled.TrySetResult();
                throw;
            }

            return "done";
        }

        [McpServerTool(Name = "stubborn_probe")]
        public async Task<string> Stubborn()
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task;
            return "done";
        }

        // The name of an expensive tool that E10 brings.
        [McpServerTool(Name = "run_export")]
        public async Task<string> Export(CancellationToken ct)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task.WaitAsync(ct);
            return "done";
        }
    }

    private Task<OidcTestHost> StartLimitsAsync(Dictionary<string, string> limits, ManualClock? clock = null, ToolGate? gate = null) =>
        StartAsync(settings: limits, clock: clock ?? new ManualClock(), configure: s =>
        {
            s.AddSingleton(gate ?? new ToolGate());
            s.AddMcpServer().WithTools<SlowTools>();
        });

    private static async Task<McpClient> ConnectAsync(OidcTestHost host, string bearer) =>
        await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" },
        }, host.SecureClient()));

    private static async Task<(bool Error, string Code, int? RetryAfter)> CallAsync(McpClient client, string tool,
        Dictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(tool, arguments ?? []);
        if (result.IsError != true)
            return (false, "", null);
        var content = result.StructuredContent!.Value;
        return (true, content.GetProperty("code").GetString()!,
            content.TryGetProperty("retryAfterSeconds", out var retry) ? retry.GetInt32() : null);
    }

    private static Dictionary<string, object?> Search() => new() { ["nodeId"] = Guid.NewGuid(), ["query"] = "x" };

    private static async Task<UserId> DiegoAsync(OidcTestHost host) => (await McpTokenAsync(host)).Diego;

    private static async Task<List<(string? Principal, string Limit)>> RateLimitedEntriesAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "mcp.rate_limited").ToListAsync();
        return [.. entries.Select(e => (e.PrincipalType.ToString(),
            JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data").GetProperty("limit").GetString()!))];
    }

    private static async Task AssertLimitedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal("rate_limited", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static async Task AssertOkAsync(OidcTestHost host, string bearer, int times)
    {
        for (var i = 0; i < times; i++)
            Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, bearer)).StatusCode);
    }

    [Fact]
    public async Task A_credential_has_requests_per_minute_and_the_window_renews()
    {
        var clock = new ManualClock();
        await using var host = await StartLimitsAsync(new() { ["Mcp:RateLimit:RequestsPerMinute"] = "10" }, clock);
        var diego = await DiegoAsync(host);
        var token = await AiTokenAsync(host, diego);

        await AssertOkAsync(host, token, 10);
        await AssertLimitedAsync(await McpAsync(host, token));
        await AssertLimitedAsync(await McpAsync(host, token));

        Assert.Equal([("Token", "requests_per_minute")], await RateLimitedEntriesAsync(host)); // aggregated
        await AssertOkAsync(host, await AiTokenAsync(host, diego), 1);
        clock.Advance(TimeSpan.FromSeconds(61));
        await AssertOkAsync(host, token, 1);
    }

    [Fact]
    public async Task Two_sessions_of_a_user_and_a_client_share_the_quota()
    {
        await using var host = await StartLimitsAsync(new() { ["Mcp:RateLimit:RequestsPerMinute"] = "10" });
        var (_, browser, clientId) = await McpClientAsync(host);
        using var disposing = browser;

        async Task<string> SessionAsync()
        {
            var (verifier, challenge) = Pkce();
            var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
            var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
            return (await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), McpResource)))).Access;
        }

        var first = await SessionAsync();
        var second = await SessionAsync();

        await AssertOkAsync(host, first, 5);
        await AssertOkAsync(host, second, 5);
        await AssertLimitedAsync(await McpAsync(host, second));
    }

    [Fact]
    public async Task The_credentials_of_a_user_add_up()
    {
        await using var host = await StartLimitsAsync(new()
        {
            ["Mcp:RateLimit:RequestsPerMinute"] = "10",
            ["Mcp:RateLimit:RequestsPerMinutePerUser"] = "12",
        });
        var diego = await DiegoAsync(host);
        string[] tokens = [await AiTokenAsync(host, diego), await AiTokenAsync(host, diego), await AiTokenAsync(host, diego)];

        foreach (var token in tokens)
            await AssertOkAsync(host, token, 4);

        await AssertLimitedAsync(await McpAsync(host, tokens[0]));
        Assert.Equal([("Token", "requests_per_minute_per_user")], await RateLimitedEntriesAsync(host));
    }

    [Fact]
    public async Task Expensive_tools_have_their_own_quota()
    {
        await using var host = await StartLimitsAsync(new() { ["Mcp:RateLimit:ExpensiveCallsPerMinute"] = "2" });
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        Assert.Equal("not_implemented", (await CallAsync(client, "search_files", Search())).Code);
        Assert.Equal("not_implemented", (await CallAsync(client, "search_files", Search())).Code);
        var third = await CallAsync(client, "search_files", Search());

        Assert.Equal((true, "rate_limited"), (third.Error, third.Code));
        Assert.InRange(third.RetryAfter!.Value, 1, 60);
        Assert.False((await CallAsync(client, "list_roots")).Error);
        Assert.Equal([("Token", "expensive_calls_per_minute")], await RateLimitedEntriesAsync(host));
    }

    [Fact]
    public async Task A_tool_that_takes_too_long_answers_timeout_and_is_cancelled()
    {
        var (clock, gate) = (new ManualClock(), new ToolGate());
        await using var host = await StartLimitsAsync(new() { ["Mcp:ToolTimeout"] = "00:00:05" }, clock, gate);
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        var call = CallAsync(client, "slow_probe");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(6));
        var result = await call.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal((true, "timeout"), (result.Error, result.Code));
        Assert.NotNull(result.RetryAfter);
        await gate.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_tool_that_ignores_the_cancellation_keeps_its_slot_until_it_ends()
    {
        var (clock, gate) = (new ManualClock(), new ToolGate());
        await using var host = await StartLimitsAsync(new()
        {
            ["Mcp:ToolTimeout"] = "00:00:05",
            ["Mcp:MaxConcurrentCallsPerCredential"] = "1",
        }, clock, gate);
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));

        var call = CallAsync(client, "stubborn_probe");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var during = await CallAsync(client, "list_roots");
        clock.Advance(TimeSpan.FromSeconds(6));
        var timedOut = await call.WaitAsync(TimeSpan.FromSeconds(30));
        var after = await CallAsync(client, "list_roots");
        gate.Release.SetResult();

        Assert.Equal("rate_limited", during.Code);
        Assert.Equal("timeout", timedOut.Code);
        Assert.Equal("rate_limited", after.Code);
        var free = await CallAsync(client, "list_roots");
        for (var i = 0; i < 50 && free.Code == "rate_limited"; i++)
            free = await CallAsync(client, "list_roots"); // the release runs after the tool ends
        Assert.False(free.Error);
    }

    [Fact]
    public async Task Expensive_calls_in_the_whole_server_answer_busy()
    {
        var gate = new ToolGate();
        await using var host = await StartLimitsAsync(new() { ["Mcp:MaxConcurrentExpensiveCalls"] = "1" }, gate: gate);
        var diego = await DiegoAsync(host);
        await using var first = await ConnectAsync(host, await AiTokenAsync(host, diego));
        await using var second = await ConnectAsync(host, await AiTokenAsync(host, diego));

        var running = CallAsync(first, "run_export");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var busy = await CallAsync(second, "search_files", Search());
        var cheap = await CallAsync(second, "list_roots");
        gate.Release.SetResult();
        await running;

        Assert.Equal((true, "busy"), (busy.Error, busy.Code));
        Assert.NotNull(busy.RetryAfter);
        Assert.False(cheap.Error);
        Assert.Equal("not_implemented", (await CallAsync(second, "search_files", Search())).Code);
    }

    [Fact]
    public async Task Written_bytes_have_a_budget_per_hour()
    {
        await using var host = await StartLimitsAsync(new() { ["Mcp:WriteFile:MaxBytesPerHourPerCredential"] = (20 * 1024 * 1024).ToString() });
        await using var client = await ConnectAsync(host, await AiTokenAsync(host, await DiegoAsync(host)));
        var arguments = new Dictionary<string, object?>
        {
            ["parentId"] = Guid.NewGuid(),
            ["name"] = "a.bin",
            ["content"] = Convert.ToBase64String(new byte[8 * 1024 * 1024]),
            ["encoding"] = "base64",
        };

        // The folder does not exist: the bytes are charged all the same.
        Assert.Equal("node_not_found", (await CallAsync(client, "write_file", arguments)).Code);
        Assert.Equal("node_not_found", (await CallAsync(client, "write_file", arguments)).Code);
        var third = await CallAsync(client, "write_file", arguments);

        Assert.Equal((true, "rate_limited"), (third.Error, third.Code));
        Assert.InRange(third.RetryAfter!.Value, 1, 3600);
        Assert.Equal([("Token", "write_bytes_per_hour")], await RateLimitedEntriesAsync(host));
    }

    [Fact]
    public async Task Anonymous_requests_only_spend_the_quota_of_401_of_their_address()
    {
        await using var host = await StartLimitsAsync(new()
        {
            ["Mcp:RateLimit:RequestsPerMinute"] = "10",
            ["Mcp:RateLimit:UnauthorizedPerMinutePerAddress"] = "30",
        });
        var token = await AiTokenAsync(host, await DiegoAsync(host));

        async Task<HttpContext> FromAsync(string address, string? bearer) => await host.Factory.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Scheme = "https";
            c.Request.Host = new HostString("localhost");
            c.Request.Path = "/mcp";
            c.Connection.RemoteIpAddress = IPAddress.Parse(address);
            if (bearer is not null) c.Request.Headers.Authorization = $"Bearer {bearer}";
        });

        // Valid requests and a foreign Origin do not count; discovery and bad credentials do.
        for (var i = 0; i < 10; i++)
            Assert.NotEqual(429, (await FromAsync("2001:db8::1", token)).Response.StatusCode);
        for (var i = 0; i < 30; i++)
            Assert.Equal(401, (await FromAsync("2001:db8::1", i < 20 ? null : "dc_ai_wrong")).Response.StatusCode);

        var limited = (await FromAsync("2001:db8::2", "dc_ai_wrong")).Response; // the same /64
        Assert.Equal(429, limited.StatusCode);
        Assert.NotEmpty(limited.Headers.RetryAfter.ToString());
        Assert.Equal(429, (await FromAsync("2001:db8::1", token)).Response.StatusCode);
        Assert.Equal(401, (await FromAsync("2001:db8:0:1::1", "dc_ai_wrong")).Response.StatusCode);
        Assert.Equal([("Anonymous", "unauthorized_per_address")], await RateLimitedEntriesAsync(host));
    }

    [Theory]
    [InlineData("Mcp:RateLimit:RequestsPerMinute", "9")]
    [InlineData("Mcp:RateLimit:RequestsPerMinutePerUser", "10001")]
    [InlineData("Mcp:RateLimit:ExpensiveCallsPerMinute", "0")]
    [InlineData("Mcp:RateLimit:UnauthorizedPerMinutePerAddress", "4")]
    [InlineData("Mcp:MaxConcurrentCallsPerCredential", "33")]
    [InlineData("Mcp:MaxConcurrentExpensiveCalls", "0")]
    [InlineData("Mcp:WriteFile:MaxBytesPerHourPerCredential", "1048576")]
    [InlineData("Mcp:ToolTimeout", "00:00:04")]
    public async Task A_limit_out_of_range_stops_the_server(string key, string value)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await StartAsync(settings: new Dictionary<string, string> { [key] = value }));

        Assert.Contains("invalid_configuration", error.ToString());
        Assert.Contains(key, error.ToString());
    }
}
