namespace DeviceCloud.Client.Tus;

/// <summary>
/// A token bank over <see cref="TimeProvider"/> with one second of burst; no limit when the rate is null. Callers reserve their bytes in
/// order of arrival and wait for the debt they leave.
/// </summary>
public sealed class BandwidthLimiter : IBandwidthLimiter
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private long? _rate;
    private double _available;
    private long _stamp;

    public BandwidthLimiter(long? bytesPerSecond, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        SetRate(bytesPerSecond);
    }

    /// <summary>Changes the limit; the new one starts with its full burst.</summary>
    public void SetRate(long? bytesPerSecond)
    {
        if (bytesPerSecond is <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerSecond));
        lock (_gate)
        {
            _rate = bytesPerSecond;
            _available = bytesPerSecond ?? 0;
            _stamp = _time.GetTimestamp();
        }
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        TimeSpan wait;
        lock (_gate)
        {
            if (_rate is not { } rate) return;
            var now = _time.GetTimestamp();
            _available = Math.Min(rate, _available + _time.GetElapsedTime(_stamp, now).TotalSeconds * rate) - bytes;
            _stamp = now;
            if (_available >= 0) return;
            wait = TimeSpan.FromSeconds(-_available / rate);
        }

        await Task.Delay(wait, _time, ct).ConfigureAwait(false);
    }
}
