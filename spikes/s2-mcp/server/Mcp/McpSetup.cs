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
        services.AddSingleton<ConfirmationTokens>();
        services.AddSingleton<DeleteConfirmation>();
        services.AddHttpContextAccessor();
        services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = ModelContextProtocol.AspNetCore.HttpServerSessionMode.Stateless)
            .AddAuthorizationFilters()
            .WithTools<SpikeTools>()
            .WithMessageFilters(filters => filters.AddIncomingFilter(ClientObservation.Messages))
            // Two filters of our own, standing for the ones of 0264 and 0283. After AddAuthorizationFilters, so a
            // call rejected by authorization never reaches them.
            .WithRequestFilters(filters => filters
                .AddCallToolFilter(Traced<CallToolResult>("audit"))
                .AddCallToolFilter(Traced<CallToolResult>("client")));

        services.AddOptions<McpServerOptions>().Configure<ApprovalStore, FilterTrace>((options, approvals, trace) =>
        {
            options.Capabilities ??= new ServerCapabilities();
            options.Capabilities.Extensions ??= new Dictionary<string, object>();
            options.Capabilities.Extensions[TasksExtension] = new JsonObject();
            options.Filters.Request.CallToolWithAlternateFilters.Add(async (context, next, cancellationToken) =>
            {
                trace.Add("tasks>");
                ResultOrAlternate<CallToolResult> result;
                try
                {
                    result = await next(context, cancellationToken);
                    trace.Add("tasks<");
                }
                catch (Exception exception)
                {
                    trace.Add($"tasks!{exception.GetType().Name}");
                    throw;
                }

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

    /// <summary>Records how the filter is entered and left; exceptions, InputRequiredException included, go on.</summary>
    private static McpRequestFilter<CallToolRequestParams, T> Traced<T>(string name) =>
        next => async (context, cancellationToken) =>
        {
            var trace = context.Services!.GetRequiredService<FilterTrace>();
            trace.Add(name + ">");
            try
            {
                var result = await next(context, cancellationToken);
                trace.Add(name + "<");
                return result;
            }
            catch (Exception exception)
            {
                trace.Add($"{name}!{exception.GetType().Name}");
                throw;
            }
        };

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
