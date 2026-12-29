using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Mcp;

/// <summary>The MCP inbound adapter (ADR-0009): stateless Streamable HTTP on <c>/mcp</c>.</summary>
public static class McpAdapter
{
    public const string Path = "/mcp";

    /// <summary>Authorization policy of <c>/mcp</c>.</summary>
    public const string PolicyName = "McpCredential";

    public static IServiceCollection AddMcpAdapter(this IServiceCollection services) => services;

    public static IApplicationBuilder UseMcpGate(this IApplicationBuilder app) => app;

    public static WebApplication MapMcpAdapter(this WebApplication app) => app;
}
