using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks, alternate results and custom methods are experimental in the SDK.

namespace S2.McpServer.Mcp;

/// <summary>
/// Streamable HTTP in stateless mode and Tasks (Q114) without WithTasks: a task only replaces the result
/// when the request declares the extension and the tool ended in an approval request.
/// </summary>
public static class McpSetup
{
    public const string ApprovalItem = "s2.approval";
    private const string TasksExtension = "io.modelcontextprotocol/tasks";
    private const long PollIntervalMs = 10_000;

    public static void AddSpikeMcp(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ApprovalStore>();
        services.AddSingleton<FakeNodes>();
        services.AddSingleton<FilterTrace>();
        services.AddSingleton<IRedemptionGate, OpenRedemptionGate>();
        services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = ModelContextProtocol.AspNetCore.HttpServerSessionMode.Stateless)
            .AddAuthorizationFilters()
            .WithTools<SpikeTools>();

        services.AddOptions<McpServerOptions>().Configure<ApprovalStore>((options, approvals) =>
        {
            options.Capabilities ??= new ServerCapabilities();
            options.Capabilities.Extensions ??= new Dictionary<string, object>();
            options.Capabilities.Extensions[TasksExtension] = new JsonObject();
            options.Filters.Request.CallToolWithAlternateFilters.Add(async (context, next, cancellationToken) =>
            {
                var result = await next(context, cancellationToken);
                return context.Items.TryGetValue(ApprovalItem, out var item) && item is Approval approval
                    && context.JsonRpcRequest.Context?.ClientCapabilities?.Extensions?.ContainsKey(TasksExtension) == true
                    ? ResultOrAlternate<CallToolResult>.FromAlternate(Created(approval), Info<CreateTaskResult>())
                    : result;
            });
            options.RequestHandlers =
            [
                TaskHandler("tasks/get", (approval, _) => Serialize<GetTaskResult>(Read(approval))),
                TaskHandler("tasks/cancel", (approval, _) => approvals.TryCancel(approval)
                    ? Serialize(new CancelTaskResult())
                    : throw NotCancellable()),
            ];

            McpServerRequestHandler TaskHandler(string method, Func<Approval, CancellationToken, JsonNode?> handle) => new()
            {
                Method = method,
                RoutingNameParameter = "taskId",
                Handler = (request, cancellationToken) =>
                {
                    var id = request.Params?["taskId"]?.GetValue<string>();
                    var approval = id is null ? null : approvals.Find(id, ApprovalStore.OwnerOf(request.User));
                    return ValueTask.FromResult(approval is null
                        ? throw new McpProtocolException("Unknown task.", McpErrorCode.InvalidParams)
                        : handle(approval, cancellationToken));
                },
            };
        });
    }

    private static McpProtocolException NotCancellable()
    {
        var exception = new McpProtocolException("The task cannot be cancelled.", McpErrorCode.InvalidParams);
        exception.Data["code"] = "approval_not_pending";
        return exception;
    }

    private static CreateTaskResult Created(Approval approval) => new()
    {
        TaskId = approval.Id,
        Status = McpTaskStatus.Working,
        StatusMessage = "Waiting for approval.",
        CreatedAt = approval.CreatedAt,
        LastUpdatedAt = approval.UpdatedAt,
        TimeToLive = Approval.Lifetime,
        PollIntervalMs = PollIntervalMs,
        ResultType = "task",
    };

    private static GetTaskResult Read(Approval approval) => approval.State == ApprovalState.Cancelled
        ? new CancelledTaskResult
        {
            TaskId = approval.Id,
            CreatedAt = approval.CreatedAt,
            LastUpdatedAt = approval.UpdatedAt,
            PollIntervalMs = PollIntervalMs,
        }
        : new WorkingTaskResult
        {
            TaskId = approval.Id,
            CreatedAt = approval.CreatedAt,
            LastUpdatedAt = approval.UpdatedAt,
            PollIntervalMs = PollIntervalMs,
        };

    private static JsonTypeInfo<T> Info<T>() =>
        (JsonTypeInfo<T>)McpTasksJsonContext.Default.GetTypeInfo(typeof(T))!;

    private static JsonNode? Serialize<T>(T value) => JsonSerializer.SerializeToNode(value, Info<T>());
}
