using System.Text.Json;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using DeviceCloud.Mcp.Tools;
using DeviceCloud.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp;

/// <summary>The MCP inbound adapter (ADR-0009): stateless Streamable HTTP on <c>/mcp</c>.</summary>
public static class McpAdapter
{
    public const string Path = McpResourceEndpoint.Path;

    /// <summary>Authorization policy of <c>/mcp</c>.</summary>
    public const string PolicyName = "McpCredential";

    public const string MeterName = "DeviceCloud.Mcp";

    private const long MiB = 1024 * 1024;
    private const long EnvelopeMargin = 64 * 1024;

    /// <summary>
    /// The scheme and the policy of <c>/mcp</c>, for a server that has something to authenticate against.
    /// <paramref name="apiScheme"/> is the scheme that validates the credential.
    /// </summary>
    public static IServiceCollection AddMcpCredential(this IServiceCollection services, string apiScheme)
    {
        services.AddAuthentication().AddScheme<McpCredentialOptions, McpCredentialHandler>(PolicyName, o => o.ApiScheme = apiScheme);
        services.AddAuthorization(o => o.AddPolicy(PolicyName,
            p => p.AddAuthenticationSchemes(PolicyName).RequireAuthenticatedUser()));
        return services;
    }

    public static IServiceCollection AddMcpAdapter(this IServiceCollection services)
    {
        // Options of this registration: AIFunctionFactory caches the tool descriptors on the serializer options, and the key
        // holds the root provider. On the static default of the SDK, a disposed Host would never be released.
        var json = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        services.AddMcpServer()
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<StorageTools>(json)
            .WithTools<ContentTools>(json)
            .WithTools<BackupTools>(json)
            .WithTools<ApprovalTools>(json)
            .WithTools<AdminTools>(json)
            // Call tool filters run in the order they are added, the first one outermost. Before them, the credential
            // (issue 0265) is checked by the HTTP pipeline. Then: limits (issue 0266), audit (issue 0267) and, innermost,
            // the errors (issue 0268), so that limits and audit see the final result.
            .WithMessageFilters(f => f.AddIncomingFilter(McpUnreadableArguments.Apply))
            .WithRequestFilters(f => f.AddCallToolFilter(McpLimitFilter.Apply).AddCallToolFilter(McpAuditFilter.Apply).AddCallToolFilter(ToolErrorFilter.Apply));

        // Program always adds both middlewares; the scheme of /mcp itself is AddMcpCredential.
        services.AddAuthentication();
        services.AddAuthorization();

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<McpLimits>();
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
            .Validate(o => o.RateLimit.RequestsPerMinute is >= 10 and <= 1000,
                "invalid_configuration: Mcp:RateLimit:RequestsPerMinute must be between 10 and 1000.")
            .Validate(o => o.RateLimit.RequestsPerMinutePerUser is >= 10 and <= 5000,
                "invalid_configuration: Mcp:RateLimit:RequestsPerMinutePerUser must be between 10 and 5000.")
            .Validate(o => o.RateLimit.ExpensiveCallsPerMinute is >= 1 and <= 200,
                "invalid_configuration: Mcp:RateLimit:ExpensiveCallsPerMinute must be between 1 and 200.")
            .Validate(o => o.RateLimit.UnauthorizedPerMinutePerAddress is >= 5 and <= 1000,
                "invalid_configuration: Mcp:RateLimit:UnauthorizedPerMinutePerAddress must be between 5 and 1000.")
            .Validate(o => o.MaxConcurrentCallsPerCredential is >= 1 and <= 32,
                "invalid_configuration: Mcp:MaxConcurrentCallsPerCredential must be between 1 and 32.")
            .Validate(o => o.MaxConcurrentExpensiveCalls is >= 1 and <= 64,
                "invalid_configuration: Mcp:MaxConcurrentExpensiveCalls must be between 1 and 64.")
            .Validate(o => o.WriteFile.MaxBytesPerHourPerCredential is >= 10 * MiB and <= 10 * 1024 * MiB,
                "invalid_configuration: Mcp:WriteFile:MaxBytesPerHourPerCredential must be between 10 MiB and 10 GiB.")
            .Validate(o => o.ReadText.MaxBytes >= 64 * 1024 && o.ReadText.MaxBytes <= 8 * MiB,
                "invalid_configuration: Mcp:ReadText:MaxBytes must be between 64 KiB and 8 MiB.")
            .Validate(o => o.ReadText.MaxBytesPerHourPerCredential is >= MiB and <= 1024 * MiB,
                "invalid_configuration: Mcp:ReadText:MaxBytesPerHourPerCredential must be between 1 MiB and 1 GiB.")
            // A read without length asks for MaxBytes: a smaller budget would always refuse it.
            .Validate(o => o.ReadText.MaxBytesPerHourPerCredential >= o.ReadText.MaxBytes,
                "invalid_configuration: Mcp:ReadText:MaxBytesPerHourPerCredential must not be smaller than Mcp:ReadText:MaxBytes.")
            .Validate(o => o.ToolTimeout >= TimeSpan.FromSeconds(5) && o.ToolTimeout <= TimeSpan.FromSeconds(300),
                "invalid_configuration: Mcp:ToolTimeout must be between 5 and 300 seconds.")
            .Validate(o => o.Tasks.PollInterval >= TimeSpan.FromSeconds(2) && o.Tasks.PollInterval <= TimeSpan.FromSeconds(60),
                "invalid_configuration: Mcp:Tasks:PollInterval must be between 2 and 60 seconds.")
            .ValidateOnStart();
        services.AddOptions<McpServerOptions>().Configure(McpTasks.Register);
        return services;
    }

    /// <summary>The switch and the body limit; goes before authentication.</summary>
    public static IApplicationBuilder UseMcpGate(this IApplicationBuilder app)
    {
        var gate = app.ApplicationServices.GetRequiredService<McpGate>();
        return app.Use(next => context => gate.InvokeAsync(context, next));
    }

    /// <summary>The limits per credential and per user; goes after authorization.</summary>
    public static IApplicationBuilder UseMcpRequestLimits(this IApplicationBuilder app)
    {
        var limits = app.ApplicationServices.GetRequiredService<McpLimits>();
        return app.Use(next => context => limits.InvokeAsync(context, next));
    }

    /// <summary>Maps <c>/mcp</c>; needs authentication and authorization in the pipeline.</summary>
    public static WebApplication MapMcpAdapter(this WebApplication app)
    {
        app.MapMcp(Path).RequireAuthorization(PolicyName).WithMetadata(new McpResourceEndpoint());
        // Only the path form of RFC 9728: the root alias does not exist.
        app.MapGet(McpAddresses.MetadataPath, (HttpContext http, IIdentitySettings identity) => Results.Json(new Dictionary<string, object>
        {
            ["resource"] = McpAddresses.Resource(http.Request, identity.Current),
            // Exactly the issuer the authorization server publishes (with its final slash): clients compare it as text.
            ["authorization_servers"] = new[] { new Uri(identity.Current.CanonicalPublicUrl).AbsoluteUri },
            ["scopes_supported"] = new[] { McpResources.Scope, "offline_access" },
            ["bearer_methods_supported"] = new[] { "header" },
            ["resource_name"] = "Device Cloud",
        })).AllowAnonymous();
        return app;
    }
}
