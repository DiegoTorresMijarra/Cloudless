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

    /// <summary>Strict address parse: four decimal octets for IPv4 (IPAddress.TryParse accepts "172.28.0"), or a valid IPv6.</summary>
    public static bool TryParseStrictAddress(string? text, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(text) || text != text.Trim())
            return false;
        if (!text.Contains(':') && (text.Split('.').Length != 4 || text.Any(c => !char.IsAsciiDigit(c) && c != '.')))
            return false;
        return IPAddress.TryParse(text, out address!);
    }

    /// <summary>Fails fast with a clear message on a malformed address or network.</summary>
    public void Validate()
    {
        foreach (var proxy in KnownProxies)
            if (!TryParseStrictAddress(proxy, out _))
                throw new InvalidOperationException($"{Section}:KnownProxies contains '{proxy}', which is not a valid IP address (use four octets, for example 172.28.0.10, or an IPv6 address).");
        foreach (var network in KnownNetworks)
            if (!TryParseNetwork(network, out _))
                throw new InvalidOperationException($"{Section}:KnownNetworks contains '{network}', which is not valid CIDR notation (for example 172.28.0.0/24).");
    }

    public static bool TryParseNetwork(string? text, out System.Net.IPNetwork network)
    {
        network = default;
        var parts = text?.Split('/');
        return parts is { Length: 2 } && TryParseStrictAddress(parts[0], out _) && System.Net.IPNetwork.TryParse(text, out network);
    }

    public static ForwardedHeadersSettings Read(IConfiguration configuration) =>
        configuration.GetSection(Section).Get<ForwardedHeadersSettings>() ?? new();
}

public static class ForwardedHeadersExtensions
{
    // TODO(0073): when Identity:LockoutScope = AccountAndSourceAddress, require Enabled = true and non-empty
    // KnownProxies/KnownNetworks here (issue 0073, epic E1). Not implemented in E0.
    public static WebApplication UseDeviceCloudForwardedHeaders(this WebApplication app)
    {
        // ASP.NET Core's own switch (ASPNETCORE_FORWARDEDHEADERS_ENABLED) registers a ForwardedHeaders middleware that trusts
        // every origin, bypassing Q35. It is added by a startup filter when the host starts, so failing here, before the
        // host runs, is enough: the implicit middleware never gets a request.
        if (bool.TryParse(app.Configuration["FORWARDEDHEADERS_ENABLED"], out var implicitSwitch) && implicitSwitch)
            throw new InvalidOperationException(
                "ASPNETCORE_FORWARDEDHEADERS_ENABLED=true makes ASP.NET Core trust X-Forwarded-* from any origin and is not allowed. " +
                "Unset it and configure Network__ForwardedHeaders__Enabled with Network__ForwardedHeaders__KnownProxies__0 or KnownNetworks__0.");

        var settings = ForwardedHeadersSettings.Read(app.Configuration);
        settings.Validate();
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
