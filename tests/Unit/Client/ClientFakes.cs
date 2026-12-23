using System.Net;
using System.Text;
using DeviceCloud.Client;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>A TimeProvider whose timers only fire when the test advances it.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => GetUtcNow().Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        DateTimeOffset target;
        lock (_gate) target = _now + by;
        while (true)
        {
            ManualTimer? due;
            lock (_gate)
            {
                due = _timers.Where(t => t.Due <= target).OrderBy(t => t.Due).FirstOrDefault();
                if (due is null)
                {
                    _now = target;
                    return;
                }
                if (due.Due > _now) _now = due.Due.Value;
                due.Due = null;
                _timers.Remove(due);
            }
            // Without the context of the test thread the continuations of the timer run inline, before the clock moves again.
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try { due.Fire(); }
            finally { SynchronizationContext.SetSynchronizationContext(context); }
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
                Due = null;
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = owner._now + dueTime;
                    owner._timers.Add(this);
                }
            }
            return true;
        }

        public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

internal sealed record SentRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public string? Header(string name) => Headers.GetValueOrDefault(name);
}

/// <summary>The fake server: records what reaches it and answers with the scripted function.</summary>
internal sealed class FakeServer(Func<SentRequest, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly List<SentRequest> _requests = [];

    public FakeServer(Func<SentRequest, HttpResponseMessage> respond) : this((r, _) => Task.FromResult(respond(r))) { }

    public IReadOnlyList<SentRequest> Requests { get { lock (_requests) return _requests.ToArray(); } }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.Concat(request.Content?.Headers.AsEnumerable() ?? [])
            .ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var sent = new SentRequest(request.Method, request.RequestUri!, headers, body);
        lock (_requests) _requests.Add(sent);
        return await respond(sent, ct);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    public static HttpResponseMessage Problem(HttpStatusCode status, string code, string extra = "") =>
        Json(status, $$"""{"title":"x","status":{{(int)status}},"code":"{{code}}"{{extra}}}""", "application/problem+json");

    public static HttpResponseMessage Ok() => Json(HttpStatusCode.OK, "{}");
}

internal sealed class FakeSession(params string[] tokens) : IDeviceSession, IAccessTokenInvalidation
{
    private int _index;

    public int Invalidations { get; private set; }

    public DeviceSessionState State => DeviceSessionState.Active;

    public Task<string> GetAccessTokenAsync(CancellationToken ct) =>
        Task.FromResult(tokens.Length == 0 ? "access-token-1" : tokens[Math.Min(_index, tokens.Length - 1)]);

    public void Invalidate(string rejected) { Invalidations++; _index++; }

    public Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct) => throw new NotSupportedException();

    public Task UnlinkAsync(bool revoke, CancellationToken ct) => throw new NotSupportedException();
}

internal static class ClientTestKit
{
    public static readonly Uri Primary = new("https://nube.example.org");
    public static readonly Uri Alternative = new("https://lan.example.org:8443");

    public static DeviceCloudClientOptions Options(params Uri[] urls) =>
        new(urls.Length == 0 ? [Primary] : urls, "devicecloud-agent-pc", "1.4.2", "windows", "x64", null);

    public static DeviceCloudChannel Channel(FakeServer server, ManualTimeProvider? time = null, IDeviceSession? session = null,
        DeviceCloudClientOptions? options = null, List<string>? log = null) =>
        new(options ?? Options(), session ?? new FakeSession(), time ?? new ManualTimeProvider(),
            log is null ? null : line => { lock (log) log.Add(line); }, server, random: () => 0.5);
}
