using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Threading.RateLimiting;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Mcp;

/// <summary>The value of the <c>limit</c> detail of <c>mcp.rate_limited</c> and of the metric.</summary>
internal static class McpLimitNames
{
    public const string RequestsPerMinute = "requests_per_minute";
    public const string RequestsPerMinutePerUser = "requests_per_minute_per_user";
    public const string UnauthorizedPerAddress = "unauthorized_per_address";
    public const string ExpensiveCallsPerMinute = "expensive_calls_per_minute";
    public const string ConcurrentCalls = "concurrent_calls_per_credential";
    public const string ConcurrentExpensiveCalls = "concurrent_expensive_calls";
    public const string WriteBytesPerHour = "write_bytes_per_hour";
    public const string ReadBytesPerHour = "read_bytes_per_hour";
}

/// <summary>
/// The state of the limits of <c>/mcp</c> (mcp.md 8). Credential and user partitions only exist for authenticated requests, and
/// every partition is dropped when it is idle.
/// </summary>
internal sealed class McpLimits : IDisposable
{
    private readonly TimeProvider _time;
    private readonly Counter<long> _rejected;
    private readonly int _maxCalls;
    private readonly int _maxExpensive;
    private readonly PartitionedRateLimiter<string> _requests;
    private readonly PartitionedRateLimiter<string> _userRequests;
    private readonly PartitionedRateLimiter<string> _expensive;
    private readonly PartitionedRateLimiter<string> _bytes;
    private readonly PartitionedRateLimiter<string> _unauthorized;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);
    private int _expensiveRunning;
    private readonly long _maxReadBytes;
    // Not a RateLimiter: what a reading does not use has to go back.
    private readonly Dictionary<string, ReadWindow> _read = new(StringComparer.Ordinal);

    public McpLimits(IOptions<McpOptions> options, TimeProvider time, IMeterFactory meters)
    {
        var o = options.Value;
        _time = time;
        _rejected = meters.Create(McpAdapter.MeterName).CreateCounter<long>("devicecloud.mcp.rate_limited");
        _maxCalls = o.MaxConcurrentCallsPerCredential;
        _maxExpensive = o.MaxConcurrentExpensiveCalls;
        _maxReadBytes = o.ReadText.MaxBytesPerHourPerCredential;

        var minute = TimeSpan.FromMinutes(1);
        // The idle timers of the limiters must not capture the ExecutionContext of whoever builds this.
        using (ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow())
        {
            _requests = Create(o.RateLimit.RequestsPerMinute, minute);
            _userRequests = Create(o.RateLimit.RequestsPerMinutePerUser, minute);
            _expensive = Create(o.RateLimit.ExpensiveCallsPerMinute, minute);
            _bytes = Create(o.WriteFile.MaxBytesPerHourPerCredential, TimeSpan.FromHours(1));
            _unauthorized = Create(o.RateLimit.UnauthorizedPerMinutePerAddress, minute);
        }
    }

    private PartitionedRateLimiter<string> Create(long limit, TimeSpan window) => PartitionedRateLimiter.Create<string, string>(
        key => RateLimitPartition.Get(key, _ => new WindowLimiter(_time, limit, window)), StringComparer.Ordinal);

    /// <summary>Null if the permits were taken; otherwise, how long until there is room.</summary>
    private static TimeSpan? Take(PartitionedRateLimiter<string> limiter, string key, int permits)
    {
        using var lease = limiter.AttemptAcquire(key, permits);
        return lease.IsAcquired ? null
            : lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : TimeSpan.FromSeconds(1);
    }

    public TimeSpan? UnauthorizedExhausted(string address) => Take(_unauthorized, address, 0);

    public void CountUnauthorized(string address) => Take(_unauthorized, address, 1);

    public TimeSpan? TakeExpensiveCall(McpCaller caller) => Take(_expensive, caller.Credential, 1);

    public TimeSpan? TakeBytes(McpCaller caller, long bytes) =>
        bytes == 0 ? null : Take(_bytes, caller.Credential, (int)Math.Min(bytes, int.MaxValue));

    /// <summary>
    /// Takes <paramref name="bytes"/> of the hourly read budget of the credential before anything is read; null if they do not fit.
    /// </summary>
    public ReadReservation? ReserveReadBytes(McpCaller caller, long bytes, out TimeSpan retryAfter)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (!_read.TryGetValue(caller.Credential, out var window) || now >= window.End)
            {
                foreach (var (key, old) in _read)
                {
                    if (now >= old.End)
                        _read.Remove(key);
                }

                _read[caller.Credential] = window = new ReadWindow { End = now + TimeSpan.FromHours(1) };
            }

            retryAfter = window.End - now;
            if (window.Used + bytes > _maxReadBytes)
                return null;
            window.Used += bytes;
            return new ReadReservation(_lock, window, bytes);
        }
    }

    /// <summary>A reservation given back to a window that is already over changes nothing.</summary>
    public sealed class ReadReservation(Lock gate, ReadWindow window, long bytes)
    {
        public void Settle(long used)
        {
            lock (gate)
                window.Used -= bytes - used;
        }
    }

    public sealed class ReadWindow
    {
        public DateTimeOffset End { get; init; }
        public long Used { get; set; }
    }

    public bool TryEnter(McpCaller caller)
    {
        lock (_lock)
        {
            var running = _calls.GetValueOrDefault(caller.Credential);
            if (running >= _maxCalls)
                return false;
            _calls[caller.Credential] = running + 1;
            return true;
        }
    }

    public void Leave(McpCaller caller)
    {
        lock (_lock)
        {
            if (--_calls[caller.Credential] == 0)
                _calls.Remove(caller.Credential);
        }
    }

    public bool TryEnterExpensive()
    {
        lock (_lock)
        {
            if (_expensiveRunning >= _maxExpensive)
                return false;
            _expensiveRunning++;
            return true;
        }
    }

    public void LeaveExpensive()
    {
        lock (_lock)
            _expensiveRunning--;
    }

    /// <summary>The 429 of the requests of an authenticated credential and of its owner.</summary>
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<McpResourceEndpoint>() is null || McpCaller.From(context.User) is not { } caller)
            return next(context);

        var (limit, retryAfter) = (McpLimitNames.RequestsPerMinute, Take(_requests, caller.Credential, 1));
        if (retryAfter is null)
            (limit, retryAfter) = (McpLimitNames.RequestsPerMinutePerUser, Take(_userRequests, caller.UserId.ToString("N"), 1));

        return retryAfter is { } wait
            ? RejectAsync(context, caller.Principal, limit, context.Connection.RemoteIpAddress?.ToString(), wait)
            : next(context);
    }

    public async Task RejectAsync(HttpContext context, AuditPrincipal who, string limit, string? address, TimeSpan retryAfter)
    {
        await RecordAsync(context.RequestServices, who, limit, address);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Seconds(retryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // The same body as the limits of the REST API.
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests",
            Extensions = { ["code"] = McpErrorCodes.RateLimited },
        }, (JsonSerializerOptions?)null, "application/problem+json", context.RequestAborted);
    }

    /// <summary>Metric and aggregated audit of a rejection; nothing of the request goes into it.</summary>
    public async Task RecordAsync(IServiceProvider services, AuditPrincipal who, string limit, string? address)
    {
        _rejected.Add(1, new KeyValuePair<string, object?>("limit", limit));
        if (services.GetService<IAuditLog>() is { } audit)
        {
            await audit.RecordAsync(new AuditRecord(_time.GetUtcNow(), who, McpAuditActions.RateLimited, AuditOutcome.Denied, null, null,
                new Dictionary<string, string> { ["limit"] = limit }, address), CancellationToken.None);
        }
    }

    public static int Seconds(TimeSpan retryAfter) => Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

    public void Dispose()
    {
        _requests.Dispose();
        _userRequests.Dispose();
        _expensive.Dispose();
        _bytes.Dispose();
        _unauthorized.Dispose();
    }
}
