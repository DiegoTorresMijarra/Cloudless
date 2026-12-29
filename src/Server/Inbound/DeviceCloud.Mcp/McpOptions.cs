namespace DeviceCloud.Mcp;

/// <summary>Configuration of the MCP adapter (section <c>Mcp</c>, mcp.md 8). <c>Mcp:Enabled</c> is a business setting, not part of it.</summary>
public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public long MaxRequestBodyBytes { get; set; } = 16 * 1024 * 1024;

    public McpWriteFileOptions WriteFile { get; set; } = new();
}

public sealed class McpWriteFileOptions
{
    public long MaxBytes { get; set; } = 10 * 1024 * 1024;
}
