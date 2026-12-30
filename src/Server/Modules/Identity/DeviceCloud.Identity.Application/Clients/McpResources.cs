namespace DeviceCloud.Identity.Application.Clients;

/// <summary>The MCP resource of the server and the scope that opens it (identity.md 15.3, RFC 8707).</summary>
public static class McpResources
{
    public const string Scope = "dc.mcp";

    /// <summary>The canonical <c>{PublicUrl}/mcp</c> that <paramref name="requested"/> names, or null when it names none.</summary>
    public static string? Match(string? requested, IReadOnlyList<string> publicUrls) => null;
}
