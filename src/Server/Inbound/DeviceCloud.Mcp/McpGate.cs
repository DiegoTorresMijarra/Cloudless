using System.Diagnostics.Metrics;
using DeviceCloud.Settings.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Mcp;

/// <summary>
/// What runs on <c>/mcp</c> before the credential is looked at: the switch <c>Mcp:Enabled</c> (404 with no body, mcp.md 2.3)
/// and the body limit (413, mcp.md 8).
/// </summary>
internal sealed class McpGate
{
    private readonly IConfiguration _configuration;
    private readonly ISettingsReader? _settings;
    private readonly long _maxBodyBytes;
    private readonly Counter<long> _disabled;

    public McpGate(IServiceProvider services, IConfiguration configuration, IOptions<McpOptions> options, IMeterFactory meters)
    {
        _configuration = configuration;
        // Only a Host with a database has the settings module; without it the environment decides.
        _settings = services.GetService<ISettingsReader>();
        _maxBodyBytes = options.Value.MaxRequestBodyBytes;
        _disabled = meters.Create(McpAdapter.MeterName).CreateCounter<long>("devicecloud.mcp.disabled_requests");
    }

    private bool Enabled => _settings is null
        ? _configuration.GetValue(McpSettingCatalog.EnabledKey, true)
        : _settings.Current.GetJson(McpSettingCatalog.EnabledKey) == "true";

    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments(McpAdapter.Path) && !path.StartsWithSegments(McpAddresses.MetadataPath))
            return next(context);

        if (!Enabled)
        {
            _disabled.Add(1);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        if (context.Request.ContentLength > _maxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return Task.CompletedTask;
        }

        // A body without a declared length is cut by the server while it is read.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = _maxBodyBytes;

        return next(context);
    }
}
