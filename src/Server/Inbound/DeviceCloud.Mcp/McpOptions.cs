namespace DeviceCloud.Mcp;

/// <summary>Configuration of the MCP adapter (section <c>Mcp</c>, mcp.md 8). <c>Mcp:Enabled</c> is a business setting, not part of it.</summary>
public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public long MaxRequestBodyBytes { get; set; } = 16 * 1024 * 1024;

    public McpWriteFileOptions WriteFile { get; set; } = new();

    public McpReadTextOptions ReadText { get; set; } = new();

    public McpRateLimitOptions RateLimit { get; set; } = new();

    public int MaxConcurrentCallsPerCredential { get; set; } = 4;

    /// <summary>In the whole server.</summary>
    public int MaxConcurrentExpensiveCalls { get; set; } = 8;

    public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public McpTasksOptions Tasks { get; set; } = new();
}

public sealed class McpTasksOptions
{
    /// <summary>How often a client is asked to read a task again.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);
}

public sealed class McpRateLimitOptions
{
    public int RequestsPerMinute { get; set; } = 120;

    public int RequestsPerMinutePerUser { get; set; } = 240;

    public int ExpensiveCallsPerMinute { get; set; } = 20;

    public int UnauthorizedPerMinutePerAddress { get; set; } = 30;
}

public sealed class McpWriteFileOptions
{
    public long MaxBytes { get; set; } = 10 * 1024 * 1024;

    public long MaxBytesPerHourPerCredential { get; set; } = 256 * 1024 * 1024;
}

public sealed class McpReadTextOptions
{
    /// <summary>The most one call of <c>read_text</c> can ask for, and what it reads by default.</summary>
    public int MaxBytes { get; set; } = 1024 * 1024;

    public long MaxBytesPerHourPerCredential { get; set; } = 64 * 1024 * 1024;
}
