using DeviceCloud.Audit.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>
/// The two layers of a sensitive tool (mcp.md 5, ADR-0012): check with the AI principal, ask the person in the client, and where that
/// is not possible leave an approval request. Every sentence comes from the operation of the module that owns the action.
/// </summary>
internal static class McpTwoLayer
{
    internal const string ApprovalMessage =
        "Esta acción necesita la aprobación de su dueño en Device Cloud. Pídele que la revise en la bandeja de aprobaciones.";

    /// <param name="parameters">Exactly the parameters of the operation.</param>
    /// <param name="nodeIds">The Nodes of the call, to answer as not found the ones the credential cannot read.</param>
    /// <param name="store">Puts in place what the parameters only name, once the operation is going to run or to be requested.</param>
    public static async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, string operation,
        object parameters, Guid[] nodeIds, CancellationToken ct, Func<Task>? store = null)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
        var handler = services.GetServices<IApprovalOperation>().OfType<IConfirmableOperation>().Single(o => o.Operation == operation);
        var json = JsonSerializer.SerializeToElement(parameters);

        Task<CallToolResult> RefusedAsync(string code) => ToolResults.ErrorAsync(code,
            services.GetRequiredService<IAuthorizationService>(), principal, ct, nodeIds);

        // Every time, also on the retry: permission and state first, so nobody is asked about what could not happen.
        var preview = await handler.PreviewAsync(principal, json, ct);
        if (preview is ConfirmationPreview.Rejected rejected)
            return await RefusedAsync(rejected.Code);
        var (question, shown) = (ConfirmationPreview.Ok)preview;

        var stop = await McpConfirmation.AskAsync(context, shown, question, async () =>
        {
            return await RequestApprovalAsync(context, operation, json, ct, RefusedAsync, store);
        }, ct);
        if (stop is not null)
            return stop;

        if (store is not null)
            await store();
        // Before it runs: what is deleted can no longer be looked at afterwards.
        var withheld = await ((IApprovalOperation)handler).WithheldFromRequesterAsync(principal, json, ct);
        return await handler.ExecuteAsync(principal, json, ct) switch
        {
            ApprovalExecution.Succeeded done => ToolResults.Ok(ApprovalExecution.Without(done.Public, withheld)),
            ApprovalExecution.Failed { Details: { } details } failed => await ToolResults.RefusalAsync(failed.Code,
                ApprovalExecution.Without(details, withheld),
                services.GetRequiredService<IAuthorizationService>(), principal, ct, nodeIds),
            ApprovalExecution.Failed failed => await RefusedAsync(failed.Code),
            _ => throw new InvalidOperationException($"Unknown result of {operation}."),
        };
    }

    private static readonly JsonSerializerOptions Parameters = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The request of an approval-only tool, refused as any other tool about its Nodes.</summary>
    /// <param name="parameters">Exactly the parameters of the operation; a null member is left out.</param>
    public static Task<CallToolResult> RequestApprovalAsync(RequestContext<CallToolRequestParams> context, string operation,
        object parameters, Guid[] nodeIds, CancellationToken ct)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
        return RequestApprovalAsync(context, operation, JsonSerializer.SerializeToElement(parameters, Parameters), ct,
            code => ToolResults.ErrorAsync(code, services.GetRequiredService<IAuthorizationService>(), principal, ct,
                nodeIds));
    }

    /// <summary>Leaves the operation waiting for its owner: what an approval-only tool does, and nothing else.</summary>
    /// <param name="refusedAsync">The answer to a request that the operation refuses.</param>
    public static async Task<CallToolResult> RequestApprovalAsync(RequestContext<CallToolRequestParams> context, string operation,
        JsonElement parameters, CancellationToken ct, Func<string, Task<CallToolResult>> refusedAsync,
        Func<Task>? store = null)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
        // Links mcp.tool.called to the request.
        var callId = context.Items.TryGetValue(AuditContextKeys.McpCallId, out var id) ? id as string : null;
        var approvals = services.GetRequiredService<IApprovalsFacade>();
        var asTask = McpTasks.Declared(context);
        var requested = await approvals.RequestAsync(principal, operation, parameters, callId, ct, asTask,
            store is null ? null : _ => store());
        // A request first answered synchronously never turns into a task (mcp.md 5.7).
        var delivered = requested switch
        {
            RequestApprovalResult.Created created => created.Approval,
            RequestApprovalResult.Existing { DeliveredAsTask: true } existing => existing.Approval,
            _ => null,
        };
        if (asTask && delivered is not null)
            McpTasks.Deliver(context, delivered.Id, delivered.CreatedAt);

        return requested switch
        {
            RequestApprovalResult.Created created => Required(services, created.Approval),
            RequestApprovalResult.Existing existing => Required(services, existing.Approval),
            RequestApprovalResult.TooMany tooMany =>
                ToolResults.Error("too_many_pending_approvals", (int)Math.Ceiling(tooMany.RetryAfter.TotalSeconds)),
            RequestApprovalResult.Rejected { Details: { } details } refused => ToolResults.Error(refused.Code, details: details),
            RequestApprovalResult.Rejected refused => await refusedAsync(refused.Code),
            _ => throw new InvalidOperationException($"Unknown result of a request of {operation}."),
        };
    }

    /// <summary>mcp.md 5.4. The address is the configured one, never the one the request was sent to.</summary>
    private static CallToolResult Required(IServiceProvider services, ApprovalSummary approval) => ToolResults.Ok(new
    {
        status = "approval_required",
        approvalId = approval.Id,
        approvalUrl = $"{services.GetRequiredService<IIdentitySettings>().Current.CanonicalPublicUrl}/approvals/{approval.Id}",
        expiresAt = approval.ExpiresAt,
        message = ApprovalMessage,
    });
}
