using System.Text.Json;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using ModelContextProtocol.Protocol;

namespace DeviceCloud.Mcp.Tools;

/// <summary>The results of mcp.md 7: what every tool answers with.</summary>
public static class ToolResults
{
    public static CallToolResult Ok<T>(T value) => NotImplemented();

    public static CallToolResult Error(string code, int? retryAfterSeconds = null, object? details = null) => NotImplemented();

    public static Task<CallToolResult> ErrorAsync(string code, IAuthorizationService authorization, CurrentPrincipal principal,
        CancellationToken ct, params Guid[] nodeIds) => Task.FromResult(NotImplemented());

    public static CallToolResult NotImplemented() => new()
    {
        IsError = true,
        StructuredContent = JsonSerializer.SerializeToElement(new { code = McpErrorCodes.NotImplemented, message = "Esta herramienta todavía no está disponible." }),
        Content = [new TextContentBlock { Text = "Esta herramienta todavía no está disponible." }],
    };
}
