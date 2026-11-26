using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace DeviceCloud.Host.Network;

/// <summary>
/// Configuration section <c>Network:ForwardedHeaders</c> (Q35, ADR-0018). Off by default. When on, only
/// X-Forwarded-For / X-Forwarded-Proto coming from <see cref="KnownProxies"/> or <see cref="KnownNetworks"/> are honoured,
/// and only the last entry (ForwardLimit = 1, the one the trusted proxy appended).
/// </summary>
public sealed class ForwardedHeadersSettings
{
    public const string Section = "Network:ForwardedHeaders";

    public bool Enabled { get; init; }

    public string[] KnownProxies { get; init; } = [];

    /// <summary>CIDR notation, for example <c>172.28.0.0/24</c>.</summary>
    public string[] KnownNetworks { get; init; } = [];

    public static ForwardedHeadersSettings Read(IConfiguration configuration) =>
        configuration.GetSection(Section).Get<ForwardedHeadersSettings>() ?? new();
}

public static class ForwardedHeadersExtensions
{
    // TODO(0073): when Identity:LockoutScope = AccountAndSourceAddress, require Enabled = true and non-empty
    // KnownProxies/KnownNetworks here (issue 0073, epic E1). Not implemented in E0.
    public static WebApplication UseDeviceCloudForwardedHeaders(this WebApplication app)
    {
        var settings = ForwardedHeadersSettings.Read(app.Configuration);
        if (!settings.Enabled)
            return app; // X-Forwarded-* are ignored

        if (settings.KnownProxies.Length == 0 && settings.KnownNetworks.Length == 0)
            throw new InvalidOperationException(
                $"{ForwardedHeadersSettings.Section}:Enabled is true but KnownProxies and KnownNetworks are empty: " +
                "declare the trusted proxies (for example Network__ForwardedHeaders__KnownProxies__0=172.28.0.10) or disable ForwardedHeaders.");

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in settings.KnownProxies)
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        foreach (var network in settings.KnownNetworks)
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));

        app.UseForwardedHeaders(options);
        return app;
    }
}
