namespace DeviceCloud.Backup.Domain;

/// <summary>Platform of the Device that owns the path of a Source.</summary>
public enum ClientPathPlatform
{
    Android,
    Windows,
    Linux,
}

/// <summary>Values of <c>reason</c> in <c>invalid_client_path</c> (backup.md 14.3).</summary>
public static class ClientPathReasons
{
    public const string InvalidFormat = "invalid_format";
    public const string NetworkPathNotSupported = "network_path_not_supported";
}

/// <summary>Issue 0148: the format of the path of a Source by platform. It only looks at the text; it never touches a file system.</summary>
public static class ClientPathRule
{
    private const string ContentScheme = "content://";

    /// <summary>The reason why the path is not valid, or null when it is.</summary>
    public static string? Check(string path, ClientPathPlatform platform, int maxChars)
    {
        // Before any other rule, so a UNC path says why whatever else is wrong with it.
        if (platform == ClientPathPlatform.Windows && IsNetworkPath(path)) return ClientPathReasons.NetworkPathNotSupported;
        return IsWellFormed(path, platform, maxChars) ? null : ClientPathReasons.InvalidFormat;
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';

    /// <summary>Two leading separators, except the <c>\\?\</c> and <c>\\.\</c> namespaces, which are not network paths.</summary>
    private static bool IsNetworkPath(string path)
    {
        if (path.Length < 2 || !IsSeparator(path[0]) || !IsSeparator(path[1])) return false;
        var windowsNamespace = path.Length > 2 && path[2] is '?' or '.' && (path.Length == 3 || IsSeparator(path[3]));
        return !windowsNamespace;
    }

    private static bool IsWellFormed(string path, ClientPathPlatform platform, int maxChars)
    {
        if (path.Length == 0 || path.Length > maxChars || path.Any(char.IsControl)) return false;
        var segments = platform == ClientPathPlatform.Windows ? path.Split('\\', '/') : path.Split('/');
        if (segments.Any(s => s is "." or "..")) return false;
        return platform switch
        {
            ClientPathPlatform.Windows => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && IsSeparator(path[2])
                && path.AsSpan(2).IndexOfAny("<>\"|?*:") < 0,
            ClientPathPlatform.Linux => path[0] == '/',
            ClientPathPlatform.Android => path[0] == '/' || (path.StartsWith(ContentScheme, StringComparison.Ordinal) && path.Length > ContentScheme.Length),
            _ => false,
        };
    }
}
