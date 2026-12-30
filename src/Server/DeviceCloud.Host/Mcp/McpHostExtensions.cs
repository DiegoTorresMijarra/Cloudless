using DeviceCloud.Host.Identity;
using DeviceCloud.Host.Settings;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Mcp;

namespace DeviceCloud.Host.Mcp;

public static class McpHostExtensions
{
    public static WebApplicationBuilder AddDeviceCloudMcp(this WebApplicationBuilder builder)
    {
        builder.BindModuleOptions<McpOptions>(McpOptions.SectionName, new McpSettingCatalog());
        builder.Services.AddMcpAdapter();
        // The same condition as MapDeviceCloudMcp (AddIdentityModule runs before).
        if (builder.Services.Any(d => d.ServiceType == typeof(IIdentitySettings)))
            builder.Services.AddMcpCredential(IdentityHostExtensions.ApiAuthenticationScheme);
        return builder;
    }

    /// <summary>The switch and the body limit of <c>/mcp</c>; goes before authentication.</summary>
    public static WebApplication UseDeviceCloudMcp(this WebApplication app)
    {
        app.UseMcpGate();
        return app;
    }

    /// <summary>The limits of <c>/mcp</c> per credential and user; goes after authorization.</summary>
    public static WebApplication UseDeviceCloudMcpLimits(this WebApplication app)
    {
        app.UseMcpRequestLimits();
        return app;
    }

    public static WebApplication MapDeviceCloudMcp(this WebApplication app)
    {
        // Like the Identity endpoints, /mcp only exists when there is something to authenticate against.
        if (app.Services.GetService<IIdentitySettings>() is not null)
            app.MapMcpAdapter();
        return app;
    }
}
