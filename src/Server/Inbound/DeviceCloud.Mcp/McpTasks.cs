using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks, alternate results and custom methods are experimental in the SDK.

namespace DeviceCloud.Mcp;

/// <summary>
/// mcp.md 5.7: an approval request seen as a task by the client that declares the extension in that request. Without
/// <c>WithTasks</c> nor a task store: the task is the request. The handlers of <c>tasks/*</c> do not pass through the filters
/// of the tools, so they apply the concurrency limit, the audit context and a scope of their own here.
/// </summary>
internal static partial class McpTasks
{
    private const string Extension = "io.modelcontextprotocol/tasks";

    /// <summary>Key of <c>context.Items</c>: the call ended in a request that is handed over as a task.</summary>
    internal const string CreatedItem = "devicecloud.mcp.task";

    private sealed record Created(Guid Id, DateTimeOffset CreatedAt);

    public static bool Declared(RequestContext<CallToolRequestParams> context) =>
        context.JsonRpcRequest.Context?.ClientCapabilities?.Extensions?.ContainsKey(Extension) == true;

    public static void Deliver(RequestContext<CallToolRequestParams> context, Guid approvalId, DateTimeOffset createdAt) =>
        context.Items[CreatedItem] = new Created(approvalId, createdAt);

    public static void Register(McpServerOptions options)
    {
        options.Capabilities ??= new ServerCapabilities();
        options.Capabilities.Extensions ??= new Dictionary<string, object>();
        options.Capabilities.Extensions[Extension] = new JsonObject();

        // Outside the filters of limits, audit and errors: it only replaces the result they leave.
        options.Filters.Request.CallToolWithAlternateFilters.Add(async (context, next, ct) =>
        {
            var services = context.Services!; // Read before next: the limit filter runs the call in a scope it disposes.
            var result = await next(context, ct);
            if (result.IsAlternate || result.Result!.IsError == true
                || !context.Items.TryGetValue(CreatedItem, out var item) || item is not Created created)
                return result;

            return ResultOrAlternate<CallToolResult>.FromAlternate(new CreateTaskResult
            {
                TaskId = created.Id.ToString(),
                Status = McpTaskStatus.Working,
                StatusMessage = McpTwoLayer.ApprovalMessage,
                CreatedAt = created.CreatedAt,
                LastUpdatedAt = created.CreatedAt,
                TimeToLive = TimeToLive(services),
                PollIntervalMs = (long)PollInterval(services).TotalMilliseconds,
                ResultType = "task",
            }, Info<CreateTaskResult>());
        });

        options.RequestHandlers =
        [
            .. options.RequestHandlers ?? [],
            Handler("tasks/get", GetAsync),
            Handler("tasks/cancel", CancelAsync),
        ];
    }

    private static async Task<JsonNode?> GetAsync(IServiceProvider services, CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        var found = await FindAsync(services, principal, id, ct);
        var url = $"{services.GetRequiredService<IIdentitySettings>().Current.CanonicalPublicUrl}/approvals/{id}";
        return Serialize(McpTaskMapping.ToTask(found, url, TimeToLive(services), PollInterval(services)));
    }

    private static async Task<JsonNode?> CancelAsync(IServiceProvider services, CurrentPrincipal principal, Guid id,
        CancellationToken ct)
    {
        await FindAsync(services, principal, id, ct);
        switch (await services.GetRequiredService<IApprovalsFacade>().CancelByRequesterAsync(principal, id, ct))
        {
            case CancelResult.Cancelled:
                return Serialize(new CancelTaskResult());
            case CancelResult.NotPending:
                var refused = new McpProtocolException("The task cannot be cancelled.", McpErrorCode.InvalidParams);
                refused.Data["code"] = "approval_not_pending";
                throw refused;
            default:
                throw Unknown();
        }
    }

    /// <summary>A request of another credential, or never handed over as a task, is not told apart from one that does not exist.</summary>
    private static async Task<RequesterApproval> FindAsync(IServiceProvider services, CurrentPrincipal principal, Guid id,
        CancellationToken ct) =>
        await services.GetRequiredService<IApprovalsFacade>().GetForRequesterAsync(principal, id, ct) is { DeliveredAsTask: true } found
            ? found
            : throw Unknown();

    private static McpProtocolException Unknown() => new("Unknown task.", McpErrorCode.InvalidParams);

    private static McpServerRequestHandler Handler(string method,
        Func<IServiceProvider, CurrentPrincipal, Guid, CancellationToken, Task<JsonNode?>> handle) => new()
        {
            Method = method,
            RoutingNameParameter = "taskId",
            Handler = async (request, ct) =>
            {
                var services = request.Services!;
                var principal = services.GetService<ICurrentPrincipalAccessor>()?.Current;
                if (McpCaller.From(request.User) is not { } caller || principal is null)
                    throw Unknown();

                var limits = services.GetRequiredService<McpLimits>();
                if (!limits.TryEnter(caller))
                {
                    await limits.RecordAsync(services, caller.Principal, McpLimitNames.ConcurrentCalls, address: null);
                    var limited = new McpProtocolException("Too many calls at once.", McpErrorCode.InvalidRequest);
                    limited.Data["code"] = McpErrorCodes.RateLimited;
                    throw limited;
                }

                try
                {
                    await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                    scope.ServiceProvider.GetService<ICurrentPrincipalPin>()?.Pin(principal);
                    var auditContext = scope.ServiceProvider.GetRequiredService<IAuditContext>();
                    if (request.User?.FindFirst(IdentityClaims.ClientId)?.Value is { } client)
                        auditContext.Set(AuditContextKeys.Client, client);
                    try
                    {
                        var id = request.Params?["taskId"] is JsonValue value && value.TryGetValue<string>(out var text)
                            && Guid.TryParse(text, out var parsed) ? parsed : throw Unknown();
                        return await handle(scope.ServiceProvider, principal, id, ct);
                    }
                    finally
                    {
                        auditContext.Remove(AuditContextKeys.Client);
                    }
                }
                catch (Exception e) when (e is not McpProtocolException && !(e is OperationCanceledException && ct.IsCancellationRequested))
                {
                    // As in the tools: neither the answer nor the log carries the message of the exception.
                    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(McpAdapter.MeterName);
                    var traceId = (Activity.Current?.TraceId ?? ActivityTraceId.CreateRandom()).ToHexString();
                    Failed(logger, method, traceId, e.GetType().FullName, e.StackTrace);
                    throw new McpProtocolException("Internal error.", McpErrorCode.InternalError);
                }
                finally
                {
                    limits.Leave(caller);
                }
            },
        };

    private static TimeSpan TimeToLive(IServiceProvider services) =>
        TimeSpan.FromDays(services.GetRequiredService<IApprovalsSettings>().Current.RetentionDays);

    private static TimeSpan PollInterval(IServiceProvider services) =>
        services.GetRequiredService<IOptions<McpOptions>>().Value.Tasks.PollInterval;

    private static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)McpTasksJsonContext.Default.GetTypeInfo(typeof(T))!;

    private static JsonNode? Serialize<T>(T value) => JsonSerializer.SerializeToNode(value, Info<T>());

    [LoggerMessage(LogLevel.Error, "MCP method {Method} failed. TraceId {TraceId}. {ExceptionType}\n{StackTrace}")]
    private static partial void Failed(ILogger logger, string method, string traceId, string? exceptionType, string? stackTrace);
}
