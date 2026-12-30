using System.Globalization;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// One <c>mcp.tool.called</c> per call that the limits let through, written when the tool really ends (mcp.md §9), and the
/// audit context of the call (authorization.md §16.3). Of the arguments only their hash and identifiers are kept.
/// </summary>
internal static class McpAuditFilter
{
    internal const string Action = McpAuditActions.ToolCalled;

    /// <summary>Key of <c>context.Items</c>: the token of the time limit, set by <see cref="McpLimitFilter"/>.</summary>
    internal const string TimeLimitItem = "devicecloud.mcp.timeLimit";

    /// <summary>Keys of <c>context.Items</c> that <c>read_text</c> fills: the byte it started at and how many it returned.</summary>
    internal const string OffsetItem = "devicecloud.mcp.offset";
    internal const string BytesReadItem = "devicecloud.mcp.bytesRead";

    /// <summary>Key of <c>context.Items</c>: a limit rejected the call inside the tool, so only <c>mcp.rate_limited</c> is left (mcp.md §9).</summary>
    internal const string RejectedByLimitItem = "devicecloud.mcp.rejectedByLimit";

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (McpCaller.From(context.User) is not { } caller)
                return await next(context, ct);

            // Read before the tool starts: later there may be no request.
            var services = context.Services!;
            var address = services.GetService<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();
            var time = services.GetRequiredService<TimeProvider>();
            var audit = services.GetRequiredService<IAuditLog>();
            var auditContext = services.GetRequiredService<IAuditContext>();
            var arguments = context.Params?.Arguments;

            var details = new Dictionary<string, string>
            {
                // The name of the registered tool: the one the client wrote could carry anything.
                ["tool"] = context.MatchedPrimitive?.Id ?? "unknown",
                [AuditContextKeys.McpCallId] = Guid.CreateVersion7().ToString(),
            };
            Put(details, AuditContextKeys.Client, context.User?.FindFirst(IdentityClaims.ClientId)?.Value);
            Put(details, "tokenId", context.User?.FindFirst(IdentityClaims.Token)?.Value);
            Put(details, "sessionId", context.User?.FindFirst(IdentityClaims.Session)?.Value);
            Put(details, "paramsHash", services.GetRequiredService<IParamsHasher>()
                .Hash(JsonSerializer.SerializeToElement(arguments ?? new Dictionary<string, JsonElement>())));
            Put(details, "approvalId", Id(arguments, "approvalId")?.ToString());
            if (arguments?.TryGetValue("includeLocation", out var location) == true
                && location.ValueKind is JsonValueKind.True or JsonValueKind.False)
                details["includeLocation"] = location.GetBoolean() ? "true" : "false";
            var node = Id(arguments, "nodeId") ?? Id(arguments, "parentId");

            auditContext.Set(AuditContextKeys.McpCallId, details[AuditContextKeys.McpCallId]);
            context.Items[AuditContextKeys.McpCallId] = details[AuditContextKeys.McpCallId];
            if (details.TryGetValue(AuditContextKeys.Client, out var client))
                auditContext.Set(AuditContextKeys.Client, client);

            var started = time.GetTimestamp();
            var (outcome, code) = ("failed", (string?)null);
            try
            {
                var result = await next(context, ct);
                (outcome, code) = Read(result, details);
                // Only when true: the result is replaced by the task outside this filter.
                if (outcome == "approval_requested" && context.Items.ContainsKey(McpTasks.CreatedItem))
                    details["asTask"] = "true";
                return result;
            }
            catch (InputRequiredException)
            {
                outcome = "confirmation_requested";
                throw;
            }
            finally
            {
                // The client was told "timeout", whatever the tool did afterwards.
                if (context.Items.TryGetValue(TimeLimitItem, out var limit) && limit is CancellationToken { IsCancellationRequested: true })
                    code = McpErrorCodes.Timeout;

                details["outcome"] = outcome;
                details["durationMs"] = ((long)time.GetElapsedTime(started).TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                Put(details, "code", code);
                Put(details, "offset", Number(context, OffsetItem));
                Put(details, "bytesRead", Number(context, BytesReadItem));

                auditContext.Remove(AuditContextKeys.McpCallId);
                auditContext.Remove(AuditContextKeys.Client);
                if (!context.Items.ContainsKey(RejectedByLimitItem))
                {
                    await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), caller.Principal, Action, outcome switch
                    {
                        "failed" => AuditOutcome.Failed,
                        "denied" => AuditOutcome.Denied,
                        _ => AuditOutcome.Succeeded,
                    }, node, null, details, address), CancellationToken.None);
                }
            }
        };

    private static (string Outcome, string? Code) Read(CallToolResult result, Dictionary<string, string> details)
    {
        var content = result.StructuredContent is { ValueKind: JsonValueKind.Object } structured ? structured : (JsonElement?)null;
        string? Text(string name) =>
            content?.TryGetProperty(name, out var value) == true && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        if (result.IsError == true)
        {
            var code = Text("code");
            var denied = code is not null
                && (code.EndsWith("_denied", StringComparison.Ordinal) || code is "superadmin_required" or "interactive_session_required");
            return (denied ? "denied" : "failed", code);
        }

        switch (Text("status"))
        {
            case "approval_required":
                if (Guid.TryParse(Text("approvalId"), out var approval))
                    details["approvalId"] = approval.ToString();
                return ("approval_requested", null);
            case "cancelled_by_user":
                return ("cancelled_by_user", null);
            default:
                return ("succeeded", null);
        }
    }

    private static string? Number(RequestContext<CallToolRequestParams> context, string key) =>
        context.Items.TryGetValue(key, out var value) && value is long number ? number.ToString(CultureInfo.InvariantCulture) : null;

    private static Guid? Id(IDictionary<string, JsonElement>? arguments, string name) =>
        arguments?.TryGetValue(name, out var value) == true && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var id) ? id : null;

    private static void Put(Dictionary<string, string> details, string key, string? value)
    {
        if (value is not null)
            details[key] = value;
    }
}
