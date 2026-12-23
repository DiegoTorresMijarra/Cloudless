using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;

namespace DeviceCloud.Backup.Application.Releases;

internal static class AgentUpdates
{
    /// <summary>The catalogue version that has a package for the agent of a Device, and whether it is newer than the one it runs.</summary>
    public static (string? Latest, bool Available) For(DeviceBackupAgent? agent, AgentReleaseSnapshot catalog) => (null, false);
}
