using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp.Tools;

/// <summary>
/// The one mapping of the refusals of the Storage use cases to tool errors, with their data. What is busy goes through to the error
/// filter, which answers it as retryable (mcp.md 7).
/// </summary>
internal static class StorageToolErrors
{
    public static async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, Guid[] nodeIds,
        Func<Task<CallToolResult>> call, CancellationToken ct)
    {
        try
        {
            return await call();
        }
        catch (Exception e) when (StorageRefusal.CodeOf(e) is { } code)
        {
            var services = context.Services!;
            return await ToolResults.RefusalAsync(code, (e as NodeException)?.Extensions, "node_not_found",
                services.GetRequiredService<IAuthorizationService>(), services.GetRequiredService<ICurrentPrincipalAccessor>().Current!,
                ct, nodeIds);
        }
    }
}
