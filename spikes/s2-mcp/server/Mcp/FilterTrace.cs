using System.Collections.Concurrent;

namespace S2.McpServer.Mcp;

/// <summary>Records the order in which the call-tool filters run and how each one is left.</summary>
public sealed class FilterTrace
{
    private readonly ConcurrentQueue<string> entries = new();

    public IReadOnlyList<string> Entries => [.. entries];

    public void Add(string entry) => entries.Enqueue(entry);
}
