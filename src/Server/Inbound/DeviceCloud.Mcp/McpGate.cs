using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.Primitives;
using DeviceCloud.Identity.Application.Settings;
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
    private readonly McpLimits _limits;
    private readonly ISettingsReader? _settings;
    private readonly long _maxBodyBytes;
    private readonly Counter<long> _disabled;

    public McpGate(IServiceProvider services, IConfiguration configuration, IOptions<McpOptions> options, IMeterFactory meters, McpLimits limits)
    {
        _configuration = configuration;
        _limits = limits;
        // Only a Host with a database has the settings module; without it the environment decides.
        _settings = services.GetService<ISettingsReader>();
        _maxBodyBytes = options.Value.MaxRequestBodyBytes;
        _disabled = meters.Create(McpAdapter.MeterName).CreateCounter<long>("devicecloud.mcp.disabled_requests");
    }

    private bool Enabled => _settings is null
        ? _configuration.GetValue(McpSettingCatalog.EnabledKey, true)
        : _settings.Current.GetJson(McpSettingCatalog.EnabledKey) == "true";

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments(McpAdapter.Path) && !path.StartsWithSegments(McpAddresses.MetadataPath))
        {
            await next(context);
            return;
        }

        if (!Enabled)
        {
            _disabled.Add(1);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Q156: a browser names the page that calls; only the addresses of the server itself may. The metadata is public.
        if (path.StartsWithSegments(McpAdapter.Path) && context.Request.Headers.Origin is { Count: > 0 } origin && !IsOwnOrigin(context, origin))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (context.Request.ContentLength > _maxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        // A body without a declared length is cut by the server while it is read.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = _maxBodyBytes;

        if (!path.StartsWithSegments(McpAdapter.Path))
        {
            await next(context);
            return;
        }

        // The quota of 401 of the address: looked at before the credential is validated, spent only by the 401.
        var address = AddressPartition.Of(context.Connection.RemoteIpAddress);
        if (_limits.UnauthorizedExhausted(address) is { } retryAfter)
        {
            await _limits.RejectAsync(context, AuditPrincipal.Anonymous, McpLimitNames.UnauthorizedPerAddress, address, retryAfter);
            return;
        }

        await next(context);
        if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            _limits.CountUnauthorized(address);
    }

    private static bool IsOwnOrigin(HttpContext context, StringValues origin) =>
        origin.Count == 1
        && context.RequestServices.GetService<IIdentitySettings>() is { } identity
        && identity.Current.PublicUrls.Any(url =>
            string.Equals(new Uri(url.ToString()!).GetLeftPart(UriPartial.Authority), origin[0], StringComparison.OrdinalIgnoreCase));
}
