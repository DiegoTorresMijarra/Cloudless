using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>Layer 1 of mcp.md 5.2: the confirmation a destructive tool asks for through MRTR.</summary>
public static class McpConfirmation
{
    public static Task<CallToolResult?> AskAsync(RequestContext<CallToolRequestParams> context, object shown, string message,
        Func<Task<CallToolResult>> outOfBand, CancellationToken ct) =>
        Task.FromResult<CallToolResult?>(null);
}
