namespace DeviceCloud.Client.Http;

/// <summary>Classification of the server paths (without the leading slash) the handlers act on.</summary>
internal static class Routes
{
    private const string Backup = "api/backup/";
    private const string Replication = "api/replication/device/";

    public static bool IsAnonymous(string route) =>
        route.StartsWith("connect/", StringComparison.Ordinal) || route.StartsWith(".well-known/", StringComparison.Ordinal);

    public static bool IsTus(string route) => route == "uploads" || route.StartsWith("uploads/", StringComparison.Ordinal);

    /// <summary>The routes that carry <c>DeviceCloud-Protocol</c>.</summary>
    public static bool IsProtocol(string route) =>
        IsTus(route) || route.StartsWith(Backup, StringComparison.Ordinal) || route.StartsWith(Replication, StringComparison.Ordinal)
        || route.StartsWith("api/uploads/", StringComparison.Ordinal);

    public static bool IsRestoreContent(string route) => route.StartsWith("api/backup/device/restore/content/", StringComparison.Ordinal);

    public static bool IsExportContent(string route) =>
        route.StartsWith(Replication, StringComparison.Ordinal) && route.Contains("/content/", StringComparison.Ordinal);

    public static bool IsTransfer(string route) => IsTus(route) || route.StartsWith("api/uploads/", StringComparison.Ordinal);

    public static bool IsBackupRequest(string route) =>
        (route.StartsWith(Backup, StringComparison.Ordinal) || route.StartsWith(Replication, StringComparison.Ordinal))
        && !IsRestoreContent(route) && !IsExportContent(route);

    /// <summary>The closed list of cliente-dotnet.md 3: nothing else is ever retried.</summary>
    public static bool IsRetryable(HttpMethod method, string route)
    {
        if (method == HttpMethod.Get)
            return route.StartsWith("api/", StringComparison.Ordinal);
        if (method != HttpMethod.Post)
            return false;
        return route.Split('/') switch
        {
            ["api", "backup", "runs"] => true,
            ["api", "backup", "runs", _, "manifest" or "replans" or "complete" or "cancel"] => true,
            ["api", "backup", "runs", _, "plan", "close"] => true,
            ["api", "uploads", _, "finalize"] => true,
            _ => false,
        };
    }
}
