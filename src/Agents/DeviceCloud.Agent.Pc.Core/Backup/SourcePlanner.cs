using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public static class SourcePlanner
{
    public static SourceChanges Plan(
        IReadOnlyList<AgentJobSource> sources, IReadOnlyList<SourceState> stored, PathRules rules) => new([], []);
}
