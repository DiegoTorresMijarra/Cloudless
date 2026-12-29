using DeviceCloud.Mcp.Tools;
using DeviceCloud.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace DeviceCloud.Mcp;

/// <summary>The MCP inbound adapter (ADR-0009): stateless Streamable HTTP on <c>/mcp</c>.</summary>
public static class McpAdapter
{
    public const string Path = "/mcp";

    /// <summary>Authorization policy of <c>/mcp</c>.</summary>
    public const string PolicyName = "McpCredential";

    public const string MeterName = "DeviceCloud.Mcp";

    private const long MiB = 1024 * 1024;
    private const long EnvelopeMargin = 64 * 1024;

    public static IServiceCollection AddMcpAdapter(this IServiceCollection services)
    {
        services.AddMcpServer()
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<StorageTools>()
            .WithTools<ContentTools>()
            .WithTools<BackupTools>()
            .WithTools<ApprovalTools>()
            .WithTools<AdminTools>();

        // Closed until the MCP credentials exist (issue 0265): no principal satisfies the policy.
        services.AddAuthorization(o => o.AddPolicy(PolicyName,
            p => p.RequireAuthenticatedUser().RequireAssertion(_ => false)));

        services.AddMetrics();
        services.AddSingleton<McpGate>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingCatalogContribution, McpSettingCatalog>());

        services.AddOptions<McpOptions>()
            .Validate(o => o.MaxRequestBodyBytes is >= MiB and <= 64 * MiB,
                "invalid_configuration: Mcp:MaxRequestBodyBytes must be between 1 and 64 MiB.")
            .Validate(o => o.WriteFile.MaxBytes is >= MiB and <= 64 * MiB,
                "invalid_configuration: Mcp:WriteFile:MaxBytes must be between 1 and 64 MiB.")
            // The largest write travels in base64 inside the JSON-RPC message.
            .Validate(o => o.MaxRequestBodyBytes >= ((4 * o.WriteFile.MaxBytes) + 2) / 3 + EnvelopeMargin,
                "invalid_configuration: Mcp:MaxRequestBodyBytes cannot hold a write of Mcp:WriteFile:MaxBytes in base64 plus 64 KiB.")
            .ValidateOnStart();
        return services;
    }

    /// <summary>The switch and the body limit; goes before authentication.</summary>
    public static IApplicationBuilder UseMcpGate(this IApplicationBuilder app)
    {
        var gate = app.ApplicationServices.GetRequiredService<McpGate>();
        return app.Use(next => context => gate.InvokeAsync(context, next));
    }

    /// <summary>Maps <c>/mcp</c>; needs authentication and authorization in the pipeline.</summary>
    public static WebApplication MapMcpAdapter(this WebApplication app)
    {
        app.MapMcp(Path).RequireAuthorization(PolicyName);
        return app;
    }
}
