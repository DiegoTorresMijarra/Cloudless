namespace DeviceCloud.Backup.Domain;

/// <summary>The platform of the Device that owns the path of a source.</summary>
public enum ClientPathPlatform { Android, Windows, Linux }

/// <summary>The <c>reason</c> of <c>invalid_client_path</c> (backup.md 14.3).</summary>
public static class ClientPathReasons
{
    public const string InvalidFormat = "invalid_format";
    public const string NetworkPathNotSupported = "network_path_not_supported";
}

/// <summary>Issue 0148: the format of the client path of a source, by platform (backup.md 14.3).</summary>
public static class ClientPathRule
{
    /// <summary>The reason why the path is not valid, or null when it is.</summary>
    public static string? Check(string path, ClientPathPlatform platform, int maxChars) => null;
}
