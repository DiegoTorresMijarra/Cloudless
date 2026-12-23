using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Compares the sources of a Job with the stored ones (agente-pc.md 4.7).</summary>
public static class SourcePlanner
{
    /// <param name="sources">The sources of the Job, in the order that gives their position.</param>
    /// <param name="stored">The stored states of that same Job.</param>
    /// <remarks>
    /// A source keeps what is remembered of it by name, or under a new name if it has the same position and folder.
    /// </remarks>
    public static SourceChanges Plan(
        IReadOnlyList<AgentJobSource> sources, IReadOnlyList<SourceState> stored, PathRules rules)
    {
        var names = sources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var taken = stored.Select(s => s.SourceName).ToHashSet(StringComparer.Ordinal);
        var renamed = new List<(string From, string To)>();
        var removed = new List<string>();
        foreach (var state in stored.OrderBy(s => s.SourcePosition))
        {
            if (names.Contains(state.SourceName))
                continue;

            var at = state.SourcePosition < sources.Count ? sources[state.SourcePosition] : null;
            if (at is not null && rules.NameComparer.Equals(at.ClientPath, state.ClientPath) && taken.Add(at.Name))
                renamed.Add((state.SourceName, at.Name));
            else
                removed.Add(state.SourceName);
        }

        return new SourceChanges(renamed, removed);
    }
}
