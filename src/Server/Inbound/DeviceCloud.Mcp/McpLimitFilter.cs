using System.Text;
using System.Text.Json;
using DeviceCloud.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// mcp.md 8: concurrency, cost, written bytes and time limit of a tool call. A call keeps its slots until the tool really ends,
/// also when the answer was already <c>timeout</c>.
/// </summary>
internal static class McpLimitFilter
{
    private const int RetryAfterSeconds = 5;

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            var services = context.Services!;
            var limits = services.GetRequiredService<McpLimits>();
            if (McpCaller.From(context.User) is not { } caller)
                return await next(context, ct);

            var name = context.Params?.Name ?? "";
            var expensive = McpToolCosts.All.GetValueOrDefault(name) == McpToolCost.Expensive;

            async Task<CallToolResult> RejectAsync(string code, string limit, int retryAfter)
            {
                await limits.RecordAsync(services, caller.Principal, limit, address: null);
                return ToolResults.Error(code, retryAfter);
            }

            if (!limits.TryEnter(caller))
                return await RejectAsync(McpErrorCodes.RateLimited, McpLimitNames.ConcurrentCalls, RetryAfterSeconds);

            var running = false; // whether the slot of the expensive calls is taken
            Task<CallToolResult>? call = null;
            CancellationTokenSource? timer = null, linked = null;
            void Release()
            {
                if (running)
                    limits.LeaveExpensive();
                limits.Leave(caller);
                linked?.Dispose();
                timer?.Dispose();
            }

            try
            {
                if (expensive)
                {
                    if (!(running = limits.TryEnterExpensive()))
                        return await RejectAsync(McpErrorCodes.Busy, McpLimitNames.ConcurrentExpensiveCalls, RetryAfterSeconds);
                    if (limits.TakeExpensiveCall(caller) is { } wait)
                        return await RejectAsync(McpErrorCodes.RateLimited, McpLimitNames.ExpensiveCallsPerMinute, McpLimits.Seconds(wait));
                }

                // Charged before the use case runs, whatever it answers.
                if (name == "write_file" && limits.TakeBytes(caller, WrittenBytes(context.Params!)) is { } later)
                    return await RejectAsync(McpErrorCodes.RateLimited, McpLimitNames.WriteBytesPerHour, McpLimits.Seconds(later));

                var options = services.GetRequiredService<IOptions<McpOptions>>().Value;
                timer = new CancellationTokenSource(options.ToolTimeout, services.GetRequiredService<TimeProvider>());
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
                call = next(context, linked.Token).AsTask();
                return await call.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (timer is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                return ToolResults.Error(McpErrorCodes.Timeout, RetryAfterSeconds);
            }
            finally
            {
                if (call is null or { IsCompleted: true })
                {
                    Release();
                }
                else
                {
                    _ = call.ContinueWith(t =>
                    {
                        _ = t.Exception; // observed: nobody waits for it any more
                        Release();
                    }, TaskScheduler.Default);
                }
            }
        };

    /// <summary>The size of the content of <c>write_file</c>, without decoding it.</summary>
    private static long WrittenBytes(CallToolRequestParams call)
    {
        if (call.Arguments?.TryGetValue("content", out var content) != true || content.ValueKind != JsonValueKind.String)
            return 0;

        var text = content.GetString()!;
        if (!call.Arguments.TryGetValue("encoding", out var encoding) || encoding.ValueKind != JsonValueKind.String
            || !string.Equals(encoding.GetString(), "base64", StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF8.GetByteCount(text);

        long digits = 0;
        foreach (var c in text)
        {
            if (c != '=' && !char.IsWhiteSpace(c))
                digits++;
        }

        return digits * 3 / 4;
    }
}
