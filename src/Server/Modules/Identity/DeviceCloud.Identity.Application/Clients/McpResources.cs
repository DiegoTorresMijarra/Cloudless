namespace DeviceCloud.Identity.Application.Clients;

/// <summary>The MCP resource of the server and the scope that opens it (identity.md 15.3, RFC 8707).</summary>
public static class McpResources
{
    public const string Scope = "dc.mcp";

    /// <summary>The canonical <c>{PublicUrl}/mcp</c> that <paramref name="requested"/> names, or null when it names none.</summary>
    /// <remarks>Exact comparison once the scheme and host are lowercased and a default port removed: nothing else is normalized.</remarks>
    public static string? Match(string? requested, IReadOnlyList<string> publicUrls)
    {
        var asked = Normalize(requested);
        return asked is null ? null : publicUrls.Select(u => Normalize($"{u.TrimEnd('/')}/mcp")).FirstOrDefault(u => u == asked);
    }

    private static string? Normalize(string? uri)
    {
        var separator = uri?.IndexOf("://", StringComparison.Ordinal) ?? -1;
        if (uri is null || separator <= 0 || uri.AsSpan().IndexOfAny('?', '#') >= 0)
            return null;
        var scheme = uri[..separator].ToLowerInvariant();
        var rest = uri[(separator + 3)..];
        var slash = rest.IndexOf('/');
        var authority = (slash < 0 ? rest : rest[..slash]).ToLowerInvariant();
        if (authority.Contains('@'))
            return null;
        var defaultPort = scheme == "https" ? ":443" : scheme == "http" ? ":80" : null;
        if (defaultPort is not null && authority.EndsWith(defaultPort, StringComparison.Ordinal))
            authority = authority[..^defaultPort.Length];
        return $"{scheme}://{authority}{(slash < 0 ? "" : rest[slash..])}";
    }
}
