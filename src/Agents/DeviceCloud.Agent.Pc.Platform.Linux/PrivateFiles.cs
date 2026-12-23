using System.Runtime.InteropServices;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Folders only their owner can enter.</summary>
internal static class PrivateFiles
{
    public const int FolderMode = 0x1C0; // 0700
    public const int FileMode = 0x180; // 0600

    /// <summary>Creates what is missing with 0700 whatever the umask; an existing folder of ours is closed to others.</summary>
    public static void EnsureFolder(LocalPath folder)
    {
        if (folder.Parent is { } parent && !Directory.Exists(parent.Value))
            EnsureFolder(parent);

        var name = Native.Text(folder.Value);
        if (Native.MkdirAt(Native.WorkingDirectory, name, FolderMode) != 0 && Marshal.GetLastPInvokeError() != Native.EEXIST)
            throw Native.Error(Marshal.GetLastPInvokeError(), folder.Value);

        using var handle = Native.Open(null, name, Native.O_RDONLY | Native.O_DIRECTORY, 0, folder.Value);
        var stat = Native.StatOf(handle, folder.Value);
        if (stat.Owner != Native.GetEuid())
            throw new UnauthorizedAccessException($"The folder belongs to another user: {folder}");
        if ((stat.Mode & 0x1FF) != FolderMode && Native.FChmod(handle, FolderMode) != 0)
            throw Native.Error(Marshal.GetLastPInvokeError(), folder.Value);
    }
}
