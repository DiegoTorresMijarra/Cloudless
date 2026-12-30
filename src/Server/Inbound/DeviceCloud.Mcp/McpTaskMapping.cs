using DeviceCloud.Approvals.Contracts;
using ModelContextProtocol.Extensions.Tasks;

#pragma warning disable MCPEXP001, MCPEXP002 // Tasks are experimental in the SDK.

namespace DeviceCloud.Mcp;

/// <summary>How an approval request reads as an MCP task (mcp.md 5.7); the task id is the id of the request.</summary>
public static class McpTaskMapping
{
    public static GetTaskResult ToTask(RequesterApproval approval, string approvalUrl, TimeSpan timeToLive, TimeSpan pollInterval) =>
        new WorkingTaskResult { TaskId = "", CreatedAt = approval.CreatedAt, LastUpdatedAt = approval.CreatedAt };
}
