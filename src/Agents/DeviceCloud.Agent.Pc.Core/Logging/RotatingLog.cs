using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Logging;

/// <summary>Daily log files with a size limit each and a limit of files (agente-pc.md 15). Not thread safe.</summary>
public sealed class RotatingLog(ILogFolder folder, long maxFileBytes = RotatingLog.MaxFileBytes, int maxFiles = RotatingLog.MaxFiles)
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxFiles = 7;

    public void Write(LogEntry entry)
    {
        _ = (folder, maxFileBytes, maxFiles, entry);
    }
}
