namespace S2.McpServer.Mcp;

/// <summary>Names of nodes are untrusted text (mcp.md 5.5).</summary>
public static class DisplayText
{
    public const int MaxNameChars = 64;
    public const int MaxListedTargets = 20;

    public static string Sanitize(string name, int maxChars = MaxNameChars) => name;

    public static string Quote(string name) => name;

    public static string Targets(IReadOnlyList<string> names) => string.Join(", ", names);
}
