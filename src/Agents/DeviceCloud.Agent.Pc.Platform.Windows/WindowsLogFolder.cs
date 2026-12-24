using System.Security.AccessControl;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>The log folder: closed to other users, reparse points never followed.</summary>
public sealed class WindowsLogFolder(LocalPath folder) : ILogFolder
{
    public IReadOnlyList<LogFile> List()
    {
        var directory = Directory();
        return !directory.Exists
            ? []
            : [.. directory.EnumerateFiles()
                .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(file => new LogFile(file.Name, file.Length))];
    }

    public void Append(string name, ReadOnlySpan<byte> content)
    {
        var directory = Directory();
        if (!directory.Exists)
        {
            directory.Parent?.Create();
            // Born closed: no moment in which another user could get in.
            WindowsPrivateAccess.NewFolder().CreateDirectory(directory.FullName);
        }
        else if (WindowsPrivateAccess.Exposure(directory.GetAccessControl()) is not null)
        {
            WindowsPrivateAccess.Close(directory);
        }

        var file = new FileInfo(PathOf(name));
        if (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnsafePathException(folder.Append(name), UnsafePathReason.Link);

        using var stream = file.Exists
            ? new FileStream(file.FullName, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete)
            : file.Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.Read | FileShare.Delete, 4096,
                FileOptions.None, WindowsPrivateAccess.NewFile());
        stream.Write(content);
    }

    public void Delete(string name)
    {
        var path = PathOf(name);
        if (Directory().Exists)
            File.Delete(path);
    }

    private string PathOf(string name) =>
        name.Length == 0 || name != Path.GetFileName(name) || name is "." or ".."
            ? throw new ArgumentException("Not a file name.", nameof(name))
            : folder.Append(name).Value;

    private DirectoryInfo Directory()
    {
        var directory = new DirectoryInfo(folder.Value);
        return directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? throw new UnsafePathException(folder, UnsafePathReason.Link)
            : directory;
    }
}
