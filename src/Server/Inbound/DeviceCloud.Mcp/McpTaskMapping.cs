using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Mcp.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks are experimental in the SDK.

namespace DeviceCloud.Mcp;

/// <summary>How an approval request reads as an MCP task (mcp.md 5.7); the task id is the id of the request.</summary>
public static class McpTaskMapping
{
    public static GetTaskResult ToTask(RequesterApproval approval, string approvalUrl, TimeSpan timeToLive, TimeSpan pollInterval)
    {
        var id = approval.ApprovalId.ToString();
        var updated = approval.DecidedAt ?? approval.CreatedAt;
        var poll = (long)pollInterval.TotalMilliseconds;

        return approval.Status switch
        {
            "pending" or "executing" => new WorkingTaskResult
            {
                TaskId = id, CreatedAt = approval.CreatedAt, LastUpdatedAt = updated, TimeToLive = timeToLive, PollIntervalMs = poll,
                StatusMessage = McpTwoLayer.ApprovalMessage,
                Meta = new JsonObject { ["approvalUrl"] = approvalUrl },
            },
            "cancelled" => new CancelledTaskResult
            {
                TaskId = id, CreatedAt = approval.CreatedAt, LastUpdatedAt = updated, TimeToLive = timeToLive, PollIntervalMs = poll,
            },
            _ => new CompletedTaskResult
            {
                TaskId = id, CreatedAt = approval.CreatedAt, LastUpdatedAt = updated, TimeToLive = timeToLive, PollIntervalMs = poll,
                Result = JsonSerializer.SerializeToElement(Final(approval), McpJsonUtilities.DefaultOptions),
            },
        };
    }

    /// <summary>The result of the call once nothing else will happen; a success reads as <c>get_approval</c>.</summary>
    private static CallToolResult Final(RequesterApproval approval) => approval.Status switch
    {
        "succeeded" => ApprovalTools.Answer(approval),
        "failed" => ToolResults.Error("execution_failed", details: approval.FailureCode is { } code
            ? new Dictionary<string, string> { ["failureCode"] = code }
            : null),
        "interrupted" => ToolResults.Error("approval_interrupted"),
        "rejected" => ToolResults.Error("approval_rejected"),
        "expired" => ToolResults.Error("approval_expired"),
        _ => throw new InvalidOperationException($"Unknown status {approval.Status} of an approval request."),
    };
}
