using System.Threading.RateLimiting;

namespace DeviceCloud.Mcp;

/// <summary>
/// A fixed window that reads the clock of the server (the limiters of <c>System.Threading.RateLimiting</c> cannot). Once its window
/// is over it reports itself idle, so the partitioned limiter drops it.
/// </summary>
internal sealed class WindowLimiter(TimeProvider time, long limit, TimeSpan window) : RateLimiter
{
    private readonly Lock _lock = new();
    private DateTimeOffset _end = time.GetUtcNow();
    private long _used;

    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (_lock)
                return time.GetUtcNow() - _end is var idle && idle >= TimeSpan.Zero ? idle : null;
        }
    }

    public override RateLimiterStatistics? GetStatistics() => null;

    /// <summary>Zero permits only asks whether there is room left.</summary>
    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var expired = now >= _end;
            var used = expired ? 0 : _used;
            if (permitCount == 0 ? used >= limit : used + permitCount > limit)
                return new Lease(expired ? window : _end - now);
            if (permitCount > 0)
            {
                if (expired)
                    _end = now + window;
                _used = used + permitCount;
            }

            return new Lease(null);
        }
    }

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        new(AttemptAcquireCore(permitCount));

    private sealed class Lease(TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => retryAfter is null;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = metadataName == MetadataName.RetryAfter.Name ? retryAfter : null;
            return metadata is not null;
        }
    }
}
