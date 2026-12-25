using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Releases;

internal static class AgentUpdates
{
    /// <summary>The catalogue version that has a package for the agent of a Device, and whether it is newer than the one it runs.</summary>
    public static (string? Latest, bool Available) For(DeviceBackupAgent? agent, AgentReleaseSnapshot catalog)
    {
        if (agent is null || !catalog.Packages.Any(p => p.Product == agent.Product && p.Os == agent.Os && (p.Arch == agent.Arch || p.Arch == "universal")))
            return (null, false);
        return (catalog.Version, SemanticVersion.IsNewer(catalog.Version, agent.Version));
    }
}
