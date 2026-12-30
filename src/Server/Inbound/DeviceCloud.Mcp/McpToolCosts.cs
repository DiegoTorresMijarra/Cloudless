namespace DeviceCloud.Mcp;

public enum McpToolCost
{
    Cheap,

    /// <summary>Counts against <c>ExpensiveCallsPerMinute</c> and <c>MaxConcurrentExpensiveCalls</c>.</summary>
    Expensive,
}

/// <summary>The cost class of every tool of the catalog (mcp.md 8); a tool without one fails a unit test.</summary>
public static class McpToolCosts
{
    public static IReadOnlyDictionary<string, McpToolCost> All { get; } = new Dictionary<string, McpToolCost>(StringComparer.Ordinal);
}
