namespace DeviceCloud.Backup.Application.Restore;

/// <summary>
/// The simultaneous downloads of each Device (issue 0185, <c>MaxConcurrentRestoreDownloadsPerDevice</c>). It lives in the process, as the
/// Host is a single one; a slot is freed once, however many times its lease is disposed.
/// </summary>
public sealed class RestoreDownloadGate
{
    private readonly Dictionary<Guid, int> _open = [];

    /// <summary>A slot of the Device, or <c>null</c> if it already has <paramref name="max"/> open.</summary>
    public IDisposable? TryEnter(Guid deviceId, int max)
    {
        lock (_open)
        {
            var count = _open.GetValueOrDefault(deviceId);
            if (count >= max) return null;
            _open[deviceId] = count + 1;
        }
        return new Slot(this, deviceId);
    }

    private void Exit(Guid deviceId)
    {
        lock (_open)
        {
            var count = _open.GetValueOrDefault(deviceId) - 1;
            if (count > 0) _open[deviceId] = count;
            else _open.Remove(deviceId);
        }
    }

    private sealed class Slot(RestoreDownloadGate gate, Guid deviceId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.Exit(deviceId);
        }
    }
}
