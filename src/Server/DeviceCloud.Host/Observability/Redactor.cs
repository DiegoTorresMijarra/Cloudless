using System.Text.RegularExpressions;

namespace DeviceCloud.Host.Observability;

/// <summary>
/// Common redaction component for logs and traces (issue 0011). Extend <see cref="SecretPrefixes"/> when an issue
/// creates a new secret prefix (0030, 0303, 0308).
/// </summary>
public static partial class Redactor
{
    /// <summary>Prefixes of secrets issued by the server (API key, agent/AI key, replication secret, ...).</summary>
    public static readonly IReadOnlyList<string> SecretPrefixes = ["dc_ak_", "dc_ai_", "dc_rp_", "dc_cs_"];

    public const string Marker = "[REDACTED]";

    private static readonly Regex SecretRx = new(
        "(?<prefix>" + string.Join('|', SecretPrefixes.Select(Regex.Escape)) + @")[A-Za-z0-9_\-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"(?<route>/api/content/)[^/?#\s""']+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ContentRouteRx();

    /// <summary>
    /// The Device link code (<c>link_code</c>, issue 0028) has no prefix, so it is recognised by its name: form
    /// (<c>link_code=XXXX-XXXX</c>) and JSON (<c>"link_code": "XXXX-XXXX"</c>, how OpenIddict logs the token request).
    /// </summary>
    [GeneratedRegex(@"(?<name>link_code""?\s*[=:]\s*""?)[^""&\s,}]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LinkCodeRx();

    /// <summary>Replaces prefixed secrets by <c>prefix[REDACTED]</c> the value of <c>link_code</c> and ticket values in <c>/api/content/{ticket}</c> by the route template.</summary>
    public static string? RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        text = SecretRx.Replace(text, m => m.Groups["prefix"].Value + Marker);
        text = LinkCodeRx().Replace(text, m => m.Groups["name"].Value + Marker);
        return ContentRouteRx().Replace(text, "${route}{ticket}");
    }

    /// <summary>Reduces an outbound URL to <c>scheme://host:port</c> (path, query, user info and fragment are secrets).</summary>
    public static string ReduceUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? $"{uri.Scheme}://{uri.Host}:{uri.Port}"
            : Marker;
}
