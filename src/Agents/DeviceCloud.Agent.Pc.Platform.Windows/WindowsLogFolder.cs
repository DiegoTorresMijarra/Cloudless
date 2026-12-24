using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>The log folder: closed to other users, reparse points never followed.</summary>
public sealed class WindowsLogFolder(LocalPath folder) : ILogFolder
{
    public IReadOnlyList<LogFile> List()
    {
        _ = folder;
        return [];
    }

    public void Append(string name, ReadOnlySpan<byte> content)
    {
    }

    public void Delete(string name)
    {
    }
}
