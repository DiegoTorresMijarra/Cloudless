using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>In-memory trace exporter stand-in: records finished activities after every earlier processor (including redaction) ran.</summary>
public sealed class CapturingProcessor : BaseProcessor<Activity>
{
    public List<(string Name, Dictionary<string, object?> Tags)> Items { get; } = [];

    /// <summary>Everything an exporter could serialise: name, tags, status description and span events with their tags.</summary>
    public List<string> Dumps { get; } = [];

    public int EventCount { get; private set; }

    public override void OnEnd(Activity data)
    {
        lock (Items)
        {
            Items.Add((data.DisplayName, data.TagObjects.ToDictionary(t => t.Key, t => t.Value)));
            var events = data.Events.ToList();
            EventCount += events.Count;
            Dumps.Add(string.Join("|", new[] { data.DisplayName, data.StatusDescription }
                .Concat(data.TagObjects.Select(t => $"{t.Key}={t.Value}"))
                .Concat(events.Select(e => e.Name + ":" + string.Join(",", e.Tags.Select(t => $"{t.Key}={t.Value}"))))));
        }
    }
}

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public List<string> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => new Capture(this);

    public void Dispose() { }

    private sealed class Capture(CapturingLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (provider.Lines)
                provider.Lines.Add(formatter(state, exception) + " " + state);
        }
    }
}

[CollectionDefinition("ObservabilityEnvironment", DisableParallelization = true)]
public class ObservabilityEnvironmentCollection;

/// <summary>Sets environment variables for the duration of a test: the exporters are chosen when the host is built,
/// before WebApplicationFactory overrides are visible, so env vars (the production mechanism) are used. Serial collection.</summary>
public sealed class EnvScope : IDisposable
{
    private readonly Dictionary<string, string?> _previous = [];

    public EnvScope(Dictionary<string, string?> variables)
    {
        foreach (var (k, v) in variables)
        {
            _previous[k] = Environment.GetEnvironmentVariable(k);
            Environment.SetEnvironmentVariable(k, v);
        }
    }

    public void Dispose()
    {
        foreach (var (k, v) in _previous)
            Environment.SetEnvironmentVariable(k, v);
    }
}

[Collection("ObservabilityEnvironment")]
public class ObservabilityTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static WebApplicationFactory<Program> Factory(CapturingProcessor? capture = null, CapturingLoggerProvider? logs = null,
        Dictionary<string, string?>? config = null, Action<IServiceCollection>? services = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            if (config is not null)
                b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));
            b.ConfigureServices(s =>
            {
                if (capture is not null)
                    s.AddOpenTelemetry().WithTracing(t => t.AddProcessor(capture));
                if (logs is not null)
                    s.AddSingleton<ILoggerProvider>(logs);
                services?.Invoke(s);
            });
        });

    [Fact]
    public async Task Health_request_produces_a_trace_and_health_stays_200_when_ready_fails()
    {
        var capture = new CapturingProcessor();
        using var f = Factory(capture, services: s => s.AddHealthChecks().AddCheck("storage-probe", () => HealthCheckResult.Unhealthy("down")));
        var client = f.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Contains("storage-probe", await ready.Content.ReadAsStringAsync());
        await Task.Delay(300);
        lock (capture.Items)
            Assert.Contains(capture.Items, i => i.Tags.TryGetValue("url.path", out var p) && (string?)p == "/health");
    }

    [Fact]
    public async Task Ready_is_200_without_registered_checks()
    {
        using var f = Factory();
        Assert.Equal(HttpStatusCode.OK, (await f.CreateClient().GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Metrics_endpoint_is_404_by_default()
    {
        using var f = Factory();
        Assert.Equal(HttpStatusCode.NotFound, (await f.CreateClient().GetAsync("/metrics")).StatusCode);
    }

    [Fact]
    public async Task Metrics_endpoint_is_served_only_on_the_configured_port_when_enabled()
    {
        var metricsPort = FreePort();
        var publicPort = FreePort();
        using var env = new EnvScope(new()
        {
            ["Observability__Metrics__Prometheus__Enabled"] = "true",
            ["Observability__Metrics__Prometheus__Port"] = metricsPort.ToString(),
        });
        using var f = Factory();
        f.UseKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, publicPort);
            o.Listen(IPAddress.Loopback, metricsPort);
        });
        f.StartServer();
        using var http = new HttpClient();
        await http.GetAsync($"http://127.0.0.1:{publicPort}/health");

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://127.0.0.1:{metricsPort}/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://127.0.0.1:{publicPort}/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://127.0.0.1:{metricsPort}/health")).StatusCode);
    }

    [Theory]
    [InlineData("http://+:8080", 8080)]
    [InlineData("http://+:8080;http://0.0.0.0:9464", 9464)]
    [InlineData(null, 5000)]
    public void Metrics_port_shared_with_the_public_api_does_not_start(string? urls, int port)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Observability__Metrics__Prometheus__Enabled"] = "true",
            ["Observability__Metrics__Prometheus__Port"] = port.ToString(),
        };
        using var env = new EnvScope(settings);
        using var f = Factory(config: urls is null ? null : new() { ["urls"] = urls });
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        var message = string.Join(" | ", Chain(ex).Select(e => e.Message));
        Assert.Contains("Observability:Metrics:Prometheus:Port", message);
    }

    [Fact]
    public void Metrics_port_bound_only_to_loopback_next_to_the_public_port_starts()
    {
        using var env = new EnvScope(new()
        {
            ["Observability__Metrics__Prometheus__Enabled"] = "true",
            ["Observability__Metrics__Prometheus__Port"] = "9464",
        });
        using var f = Factory(config: new() { ["urls"] = "http://+:8080;http://127.0.0.1:9464" });
        f.CreateClient();
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            yield return e;
    }

    [Fact]
    public async Task Authorization_header_and_password_body_never_reach_the_logs()
    {
        var logs = new CapturingLoggerProvider();
        using var f = Factory(logs: logs);
        var client = f.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/health") { Content = new StringContent("{\"password\":\"hunter2-secret\"}") };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer dc_ai_SuperSecret");
        await client.SendAsync(req);
        lock (logs.Lines)
        {
            Assert.NotEmpty(logs.Lines);
            Assert.DoesNotContain(logs.Lines, l => l.Contains("hunter2-secret") || l.Contains("SuperSecret"));
        }
    }

    [Fact]
    public async Task Outbound_http_call_trace_keeps_only_scheme_host_port()
    {
        var capture = new CapturingProcessor();
        var logs = new CapturingLoggerProvider();
        var remotePort = FreePort();
        var remote = WebApplication.CreateBuilder().Build();
        remote.Urls.Add($"http://127.0.0.1:{remotePort}");
        remote.MapGet("/mi-tema-secreto", () => "ok");
        await remote.StartAsync();
        try
        {
            using var f = Factory(capture, logs, services: s => s.AddHttpClient("webhook"));
            var clients = f.Services.GetRequiredService<IHttpClientFactory>();
            var response = await clients.CreateClient("webhook").GetAsync($"http://127.0.0.1:{remotePort}/mi-tema-secreto?auth=abc");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await Task.Delay(300);

            lock (capture.Items)
            {
                var span = Assert.Single(capture.Items, i => i.Tags.ContainsKey("url.full"));
                Assert.Equal($"http://127.0.0.1:{remotePort}", span.Tags["url.full"]);
                // Only the outbound (client) span: the in-process test server also records its own inbound span.
                Assert.False(span.Name.Contains("secreto")
                    || span.Tags.Values.Any(v => v?.ToString()?.Contains("mi-tema-secreto") == true || v?.ToString()?.Contains("auth=abc") == true));
            }

            lock (logs.Lines)
                Assert.DoesNotContain(logs.Lines, l => l.Contains("mi-tema-secreto") || l.Contains("auth=abc"));
        }
        finally
        {
            await remote.StopAsync();
        }
    }

    /// <summary>Adds a middleware at the start of the pipeline: tags the server span with raw secrets, or throws on /boom.</summary>
    private sealed class ProbeStartup : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nxt) =>
            {
                Activity.Current?.SetTag("x", "dc_ai_AbC123 dc_rp_XyZ789");
                if (context.Request.Path == "/boom")
                    throw new InvalidOperationException("boom dc_ai_LeakInException");
                await nxt();
            });
            next(app);
        };
    }

    [Fact]
    public async Task Prefixed_secrets_in_the_route_and_in_a_span_tag_are_redacted_in_the_exported_span()
    {
        var capture = new CapturingProcessor();
        using var f = Factory(capture, services: s => s.AddSingleton<IStartupFilter, ProbeStartup>());
        await f.CreateClient().GetAsync("/health/dc_ai_RouteSecret1");
        await Task.Delay(300);
        lock (capture.Items)
        {
            Assert.NotEmpty(capture.Dumps);
            var all = string.Join("\n", capture.Dumps);
            Assert.Contains("dc_ai_[REDACTED]", all);
            Assert.Contains("dc_rp_[REDACTED]", all);
            Assert.DoesNotContain("AbC123", all);
            Assert.DoesNotContain("XyZ789", all);
            Assert.DoesNotContain("RouteSecret1", all);
        }
    }

    [Fact]
    public async Task Exception_secrets_never_reach_exported_spans_because_RecordException_is_off()
    {
        var capture = new CapturingProcessor();
        using var f = Factory(capture, services: s => s.AddSingleton<IStartupFilter, ProbeStartup>());
        try { await f.CreateClient().GetAsync("/boom"); } catch (InvalidOperationException) { }
        await Task.Delay(300);
        lock (capture.Items)
        {
            Assert.Contains(capture.Dumps, d => d.Contains("/boom"));
            Assert.Equal(0, capture.EventCount); // would be > 0 if someone turns RecordException on
            Assert.DoesNotContain(capture.Dumps, d => d.Contains("LeakInException"));
        }
    }

    private static async Task<(WebApplication App, List<string> Paths, string Url)> StartCollector()
    {
        var paths = new List<string>();
        var port = FreePort();
        var app = WebApplication.CreateBuilder().Build();
        app.Urls.Add($"http://127.0.0.1:{port}");
        app.MapPost("/{**path}", (string path) =>
        {
            lock (paths) paths.Add("/" + path);
            return Results.Ok();
        });
        await app.StartAsync();
        return (app, paths, $"http://127.0.0.1:{port}");
    }

    [Fact]
    public async Task Otlp_enabled_sends_traces_and_runtime_metrics_to_the_collector()
    {
        var (collector, paths, url) = await StartCollector();
        try
        {
            using var env = new EnvScope(new()
            {
                ["Observability__Otlp__Enabled"] = "true",
                ["Observability__Otlp__Protocol"] = "HttpProtobuf",
                ["Observability__Otlp__Endpoint"] = url,
            });
            await using (var f = Factory())
            {
                await f.CreateClient().GetAsync("/health");
                await Task.Delay(200);
                f.Services.GetRequiredService<TracerProvider>().ForceFlush(10_000);
                f.Services.GetRequiredService<MeterProvider>().ForceFlush(10_000);
            }

            for (var i = 0; i < 50; i++)
            {
                lock (paths)
                    if (paths.Contains("/v1/traces") && paths.Contains("/v1/metrics"))
                        break;
                await Task.Delay(100);
            }

            lock (paths)
            {
                Assert.Contains("/v1/traces", paths);
                Assert.Contains("/v1/metrics", paths);
            }
        }
        finally
        {
            await collector.StopAsync();
        }
    }

    [Fact]
    public async Task Otlp_disabled_by_default_never_contacts_a_collector()
    {
        var (collector, paths, url) = await StartCollector();
        try
        {
            using (new EnvScope(new() { ["Observability__Otlp__Endpoint"] = url, ["Observability__Otlp__Protocol"] = "HttpProtobuf" }))
            using (var f = Factory())
            {
                await f.CreateClient().GetAsync("/health");
            }

            lock (paths) Assert.Empty(paths);
        }
        finally
        {
            await collector.StopAsync();
        }
    }

    [Fact]
    public async Task Console_logs_in_Development_are_redacted()
    {
        // The console logger writes from a background thread and its Dispose joins that thread with a short timeout,
        // so under load the line can still be queued after the host is gone: wait for our own (marker-tagged) line.
        var marker = $"marker-{Guid.NewGuid():N}";
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            await using (var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseEnvironment("Development")))
            {
                var logger = f.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test");
                logger.LogWarning("{Marker} leaked key dc_ai_x and dc_rp_y", marker);
            }

            string? line = null;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (line is null && DateTime.UtcNow < deadline)
            {
                line = captured.ToString().Split('\n').FirstOrDefault(l => l.Contains(marker));
                if (line is null)
                    await Task.Delay(50);
            }

            Assert.True(line is not null, "the console logger never wrote the test line");
            Assert.Contains("dc_ai_[REDACTED]", line);
            Assert.DoesNotContain("dc_ai_x", line);
            Assert.DoesNotContain("dc_rp_y", line);
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
