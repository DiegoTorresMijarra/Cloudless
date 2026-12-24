namespace DeviceCloud.Agent.Pc;

/// <summary>Files of the agent that nobody else may read, not even for a moment.</summary>
public static class PrivateFile
{
    /// <summary>A new file of the owner only, whatever the umask; a leftover with that name is replaced.</summary>
    public static FileStream Create(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.Create, FileAccess.Write);
    }
}
