using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Mcp.Tools;

/// <summary>The error results of mcp.md 7.1: <c>isError</c> with <c>{code, message}</c> and a message in Spanish.</summary>
internal static class ToolResults
{
    public static CallToolResult NotImplemented() =>
        Error(McpErrorCodes.NotImplemented, "Esta herramienta todavía no está disponible.");

    private static CallToolResult Error(string code, string message) => new()
    {
        IsError = true,
        StructuredContent = JsonSerializer.SerializeToElement(new { code, message }),
        Content = [new TextContentBlock { Text = message }],
    };
}
