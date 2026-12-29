using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace DeviceCloud.Host.Observability;

/// <summary>Configuration section <c>Observability</c> (appsettings.json / environment variables <c>Observability__...</c>).</summary>
public sealed class ObservabilityOptions
{
    public const string Section = "Observability";

    public OtlpOptions Otlp { get; init; } = new();

    public MetricsOptions Metrics { get; init; } = new();

    public sealed class OtlpOptions
    {
        public bool Enabled { get; init; }

        public string? Endpoint { get; init; }

        /// <summary>"Grpc" or "HttpProtobuf".</summary>
        public string Protocol { get; init; } = "Grpc";
    }

    public sealed class MetricsOptions
    {
        public PrometheusOptions Prometheus { get; init; } = new();
    }

    public sealed class PrometheusOptions
    {
        public bool Enabled { get; init; }

        /// <summary>Local port that serves /metrics. The operator binds that port to a private interface (ADR-0018).</summary>
        public int Port { get; init; } = 9464;
    }
}

public static class ObservabilityExtensions
{
    public static WebApplicationBuilder AddDeviceCloudObservability(this WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();

        // Logs: JSON on the .NET console provider in production; never the full URI of IHttpClientFactory calls.
        builder.Logging.AddConsoleFormatter<RedactingJsonConsoleFormatter, ConsoleFormatterOptions>();
        // Same redacting JSON formatter in every environment (also Development): no log line skips the Redactor.
        builder.Logging.AddConsole(o => o.FormatterName = RedactingJsonConsoleFormatter.FormatterName);
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("devicecloud-server"));

        var options = ReadOptions(builder.Configuration);

        otel.WithTracing(t =>
        {
            // RecordException stays off: span events cannot be rewritten by the redacting processor.
            t.AddAspNetCoreInstrumentation(o => o.RecordException = false).AddHttpClientInstrumentation(o => o.RecordException = false);
            t.AddProcessor(new RedactingActivityProcessor()); // before every exporter
            if (development)
                t.AddConsoleExporter();
            if (options.Otlp.Enabled)
                t.AddOtlpExporter(o => ConfigureOtlp(o, options.Otlp, "v1/traces"));
        });

        otel.WithMetrics(m =>
        {
            m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation();
            m.AddMeter("DeviceCloud.Identity"); // identity.token.rejected (issue 0030)
            m.AddMeter("DeviceCloud.Mcp"); // devicecloud.mcp.disabled_requests (issue 0264)
            if (development)
                m.AddConsoleExporter();
            if (options.Otlp.Enabled)
                m.AddOtlpExporter(o => ConfigureOtlp(o, options.Otlp, "v1/metrics"));
            if (options.Metrics.Prometheus.Enabled)
                m.AddPrometheusExporter();
        });

        builder.Services.AddHealthChecks(); // modules register their readiness checks here

        return builder;
    }

    public static WebApplication UseDeviceCloudObservability(this WebApplication app)
    {
        var options = ReadOptions(app.Configuration);

        if (options.Metrics.Prometheus.Enabled)
        {
            var port = options.Metrics.Prometheus.Port;
            ValidateMetricsPort(port, app.Configuration["urls"]);
            // The metrics port serves nothing but /metrics; the public port never serves /metrics.
            app.Use(async (context, next) =>
            {
                if (context.Connection.LocalPort == port && !context.Request.Path.StartsWithSegments("/metrics"))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await next();
            });
            app.UseOpenTelemetryPrometheusScrapingEndpoint(context => context.Connection.LocalPort == port && context.Request.Path == "/metrics");
        }

        app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { ResponseWriter = WriteReadiness });
        return app;
    }

    /// <summary>
    /// The metrics port must not be one the public API listens on. Whether a given port is "public" cannot be known from the
    /// address list alone, so the rule is: the port may appear in ASPNETCORE_URLS only bound to a loopback address, and it
    /// must not be Kestrel's default API port (5000) when no URLs are configured.
    /// </summary>
    internal static void ValidateMetricsPort(int port, string? urls)
    {
        if (port is < 1 or > 65535)
            throw new InvalidOperationException($"Observability:Metrics:Prometheus:Port {port} is not a valid port.");
        if (string.IsNullOrWhiteSpace(urls))
        {
            if (port == 5000)
                throw new InvalidOperationException("Observability:Metrics:Prometheus:Port is 5000, the default port of the public API.");
            return;
        }

        foreach (var entry in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var scheme = entry.IndexOf("://", StringComparison.Ordinal);
            var hostAndPort = (scheme >= 0 ? entry[(scheme + 3)..] : entry).TrimEnd('/');
            var colon = hostAndPort.LastIndexOf(':');
            if (colon < 0 || !int.TryParse(hostAndPort[(colon + 1)..], out var listenPort) || listenPort != port)
                continue;
            var host = hostAndPort[..colon].Trim('[', ']');
            var loopback = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
            if (!loopback)
                throw new InvalidOperationException(
                    $"Observability:Metrics:Prometheus:Port {port} is also listed in ASPNETCORE_URLS ('{entry}') on a non-loopback address, where the public API would listen. " +
                    "Use a different port or bind the metrics port to a private interface (for example http://127.0.0.1:9464).");
        }
    }

    private static ObservabilityOptions ReadOptions(IConfiguration configuration) =>
        configuration.GetSection(ObservabilityOptions.Section).Get<ObservabilityOptions>() ?? new();

    private static void ConfigureOtlp(OtlpExporterOptions o, ObservabilityOptions.OtlpOptions cfg, string httpSignalPath)
    {
        var http = string.Equals(cfg.Protocol, "HttpProtobuf", StringComparison.OrdinalIgnoreCase);
        o.Protocol = http ? OtlpExportProtocol.HttpProtobuf : OtlpExportProtocol.Grpc;
        if (!string.IsNullOrWhiteSpace(cfg.Endpoint))
        {
            // With code-set endpoints the HTTP exporter does not append the signal path by itself.
            var endpoint = http ? cfg.Endpoint.TrimEnd('/') + "/" + httpSignalPath : cfg.Endpoint;
            o.Endpoint = new Uri(endpoint);
        }
    }

    // Names and statuses only: failure descriptions and exceptions may carry secrets.
    private static Task WriteReadiness(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString() });
        return context.Response.WriteAsync(JsonSerializer.Serialize(new { status = report.Status.ToString(), checks }));
    }
}
