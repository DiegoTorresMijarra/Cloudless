using System.Runtime.InteropServices;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>The log folder: 0700, files born 0600, links never followed.</summary>
public sealed class LinuxLogFolder(LocalPath folder) : ILogFolder
{
    public IReadOnlyList<LogFile> List()
    {
        using var directory = OpenExisting();
        if (directory is null)
            return [];

        var files = new List<LogFile>();
        foreach (var name in Native.ReadNames(directory, folder.Value))
        {
            if (Native.TryStat(directory, name, out _) is { IsFile: true } stat)
                files.Add(new LogFile(Encoding.UTF8.GetString(name, 0, name.Length - 1), stat.Size));
        }

        return files;
    }

    public void Append(string name, ReadOnlySpan<byte> content)
    {
        CheckName(name);
        RefuseLink();
        PrivateFiles.EnsureFolder(folder);
        using var directory = OpenExisting() ?? throw new DirectoryNotFoundException(folder.Value);
        // Non blocking: a pipe planted with the name of a log file must not hang the writer.
        using var file = Native.Open(directory, Native.Text(name),
            Native.O_WRONLY | Native.O_APPEND | Native.O_CREAT | Native.O_NOFOLLOW | Native.O_NONBLOCK,
            PrivateFiles.FileMode, name);
        var stat = Native.StatOf(file, name);
        if (!stat.IsFile || stat.Owner != Native.GetEuid())
            throw new UnauthorizedAccessException($"Not a log file of this user: {name}");
        if ((stat.Mode & 0x1FF) != PrivateFiles.FileMode && Native.FChmod(file, PrivateFiles.FileMode) != 0)
            throw Native.Error(Marshal.GetLastPInvokeError(), name);

        RandomAccess.Write(file, content, stat.Size);
    }

    public void Delete(string name)
    {
        CheckName(name);
        using var directory = OpenExisting();
        if (directory is null || Native.UnlinkAt(directory, Native.Text(name), 0) == 0)
            return;

        var errno = Marshal.GetLastPInvokeError();
        if (errno != Native.ENOENT)
            throw Native.Error(errno, name);
    }

    private static void CheckName(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/'))
            throw new ArgumentException("Not a file name.", nameof(name));
    }

    // Null while the folder does not exist.
    private SafeFileHandle? OpenExisting()
    {
        RefuseLink();
        var handle = Native.TryOpen(null, Native.Text(folder.Value),
            Native.O_RDONLY | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out var errno);
        return handle ?? (errno == Native.ENOENT ? null : throw Native.Error(errno, folder.Value));
    }

    private void RefuseLink()
    {
        if (Native.TryStat(null, Native.Text(folder.Value), out _) is { IsLink: true })
            throw new UnsafePathException(folder, UnsafePathReason.Link);
    }
}
