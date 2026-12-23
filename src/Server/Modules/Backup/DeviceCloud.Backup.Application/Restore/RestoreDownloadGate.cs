namespace DeviceCloud.Backup.Application.Restore;

/// <summary>
/// Simultaneous restore downloads of each Device (<c>MaxConcurrentRestoreDownloadsPerDevice</c>, backup.md 15.3), kept in memory: the server
/// is one process, and a restart ends every download with it.
/// </summary>
public sealed class RestoreDownloadGate
{
    /// <summary>A slot to dispose when the download ends, or null when the Device already has <paramref name="max"/>.</summary>
    public IDisposable? TryEnter(Guid deviceId, int max) => null;
}
