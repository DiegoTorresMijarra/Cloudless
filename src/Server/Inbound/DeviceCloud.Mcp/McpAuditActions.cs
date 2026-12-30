namespace DeviceCloud.Mcp;

/// <summary>Audit actions written by the MCP adapter (mcp.md §9).</summary>
public static class McpAuditActions
{
    public const string ToolCalled = "mcp.tool.called";
    public const string AccessDenied = "mcp.access.denied";
    public const string RateLimited = "mcp.rate_limited";
    public const string ConfirmationRejected = "mcp.confirmation.rejected";
}
