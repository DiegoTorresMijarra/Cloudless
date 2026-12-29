using DeviceCloud.Mcp;

namespace DeviceCloud.Host.Mcp;

public static class McpHostExtensions
{
    public static WebApplicationBuilder AddDeviceCloudMcp(this WebApplicationBuilder builder)
    {
        builder.Services.AddMcpAdapter();
        return builder;
    }

    /// <summary>The switch and the body limit of <c>/mcp</c>; goes before authentication.</summary>
    public static WebApplication UseDeviceCloudMcp(this WebApplication app)
    {
        app.UseMcpGate();
        return app;
    }

    public static WebApplication MapDeviceCloudMcp(this WebApplication app)
    {
        app.MapMcpAdapter();
        return app;
    }
}
