namespace DeviceCloud.Agent.Pc;

/// <summary>Files of the agent that nobody else may read, not even for a moment.</summary>
public static class PrivateFile
{
    /// <summary>A new file of the owner only, whatever the umask; a leftover with that name is replaced.</summary>
    public static FileStream Create(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        File.Delete(path);
        return new FileStream(path, options);
    }
}
