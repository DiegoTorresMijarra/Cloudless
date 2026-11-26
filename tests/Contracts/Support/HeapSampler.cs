namespace DeviceCloud.Contract.Tests.Support;

/// <summary>Samples the managed heap every 250 ms (after a full collection) on a background thread and reports the maximum growth over the starting size.</summary>
public sealed class HeapSampler : IDisposable
{
    private readonly long _baseline = GC.GetTotalMemory(forceFullCollection: true);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private long _max;

    public HeapSampler()
    {
        _max = _baseline;
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var now = GC.GetTotalMemory(forceFullCollection: true); // live memory: garbage not yet collected is not retention
                if (now > Interlocked.Read(ref _max))
                    Interlocked.Exchange(ref _max, now);
                try { await Task.Delay(250, _stop.Token); } catch (OperationCanceledException) { }
            }
        });
    }

    /// <summary>Stops sampling; returns the maximum growth of the managed heap in bytes.</summary>
    public long Stop()
    {
        _stop.Cancel();
        _loop.Wait();
        _max = Math.Max(_max, GC.GetTotalMemory(forceFullCollection: true));
        return Math.Max(0, _max - _baseline);
    }

    public void Dispose() => _stop.Dispose();
}
