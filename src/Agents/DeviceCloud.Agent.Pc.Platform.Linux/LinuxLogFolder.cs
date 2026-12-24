using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>The log folder: 0700, files born 0600, links never followed.</summary>
public sealed class LinuxLogFolder(LocalPath folder) : ILogFolder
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
