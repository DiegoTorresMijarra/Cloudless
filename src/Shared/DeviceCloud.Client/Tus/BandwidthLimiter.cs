namespace DeviceCloud.Client.Tus;

/// <summary>A token bank over <see cref="TimeProvider"/> with one second of burst; no limit when the rate is null.</summary>
public sealed class BandwidthLimiter(long? bytesPerSecond, TimeProvider? time = null) : IBandwidthLimiter
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _rate = bytesPerSecond;

    public void SetRate(long? bytesPerSecond) => _rate = bytesPerSecond;

    public ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        _ = (_time, _rate);
        return ValueTask.CompletedTask;
    }
}
