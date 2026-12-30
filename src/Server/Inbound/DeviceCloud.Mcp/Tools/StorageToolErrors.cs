using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp.Tools;

/// <summary>The refusals of the Storage use cases that write, as tool errors with their data.</summary>
internal static class StorageToolErrors
{
    private const int BusyRetryAfterSeconds = 5;

    public static async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, Guid[] nodeIds,
        Func<Task<CallToolResult>> call, CancellationToken ct)
    {
        var services = context.Services!;
        Task<CallToolResult> RefusedAsync(string code) => ToolResults.ErrorAsync(code, services.GetRequiredService<IAuthorizationService>(),
            services.GetRequiredService<ICurrentPrincipalAccessor>().Current!, ct, nodeIds);
        try
        {
            return await call();
        }
        catch (NodeException e) when (e.Extensions is { } data)
        {
            return ToolResults.Error(e.Code, details: data.ToDictionary(p => p.Key, p => Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture) ?? ""));
        }
        catch (Exception e) when (StorageRefusal.CodeOf(e) is { } code)
        {
            return await RefusedAsync(code);
        }
        catch (StorageBusyException)
        {
            return ToolResults.Error(McpErrorCodes.Busy, BusyRetryAfterSeconds);
        }
    }
}
