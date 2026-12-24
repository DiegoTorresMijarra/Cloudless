using System.Threading.RateLimiting;
using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class RequestLimitsExtensions
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>Registers the limiters as singletons of the container, so the container disposes them with the Host (they hold timers).</summary>
    public static IServiceCollection AddBackupRequestLimits(this IServiceCollection services) =>
        services.AddSingleton<BackupRequestLimiters>();

    /// <summary>
    /// Per-Device limits (issue 0126, backup.md 9; Q76): <c>ProtocolRequestsPerMinute</c> for <c>/api/backup/*</c> and
    /// <c>TusRequestsPerMinute</c> for <c>/uploads</c> (except PATCH, which has its own concurrency gate) and <c>/api/uploads/*</c>.
    /// A Pwa Session is counted per user on the same upload paths with <c>Ingest:InteractiveTusRequestsPerMinute</c> (issue 0147, ingest.md 12.8).
    /// <c>AgentPackageDownloadsPerMinute</c> counts the downloads of <c>/api/agent-releases/packages/*</c> per Device or per user (issue 0181).
    /// <c>RestoreRequestsPerMinute</c> counts the content downloads of a restore, one per request, apart from the protocol (issue 0185).
    /// No other Session is counted, so a request denied for its Session kind consumes no quota. It runs after authentication and after
    /// the version filter (a 426 consumes no quota). The limit is read from the validated settings when the partition of a Device is created.
    /// Rejections are <c>429 rate_limited</c> with <c>Retry-After</c>.
    /// </summary>
    public static IApplicationBuilder UseBackupRequestLimits(this IApplicationBuilder app)
    {
        var limiters = app.ApplicationServices.GetRequiredService<BackupRequestLimiters>();
        var protocol = limiters.Protocol;
        var tus = limiters.Tus;
        var interactive = limiters.Interactive;
        var packages = limiters.Packages;
        var restore = limiters.Restore;

        return app.Use(async (http, next) =>
        {
            var scope = Kind(http);
            var principal = scope == Scope.None ? null : CurrentPrincipalMapper.TryMap(http.User);
            var limiter = principal switch
            {
                { Type: PrincipalType.Device, SessionKind: SessionKind.Device } => scope switch { Scope.Protocol => protocol, Scope.Tus => tus, Scope.Restore => restore, _ => packages },
                { Type: PrincipalType.User, SessionKind: SessionKind.Pwa } when scope == Scope.Tus => interactive,
                { Type: PrincipalType.User, SessionKind: SessionKind.Pwa } when scope == Scope.Packages => packages,
                _ => null,
            };
            if (limiter is null)
            {
                await next(http);
                return;
            }
            http.Items[PartitionKey] = principal!.PrincipalId;
            using var lease = await limiter.AcquireAsync(http, 1, http.RequestAborted);
            if (lease.IsAcquired)
            {
                await next(http);
                return;
            }
            http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await http.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Extensions = { ["code"] = ProtocolErrorCodes.RateLimited },
            }, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", http.RequestAborted);
        });
    }

    /// <summary>The id the limiter partitions by: the Device, or the user for a Pwa Session.</summary>
    internal const string PartitionKey = "DeviceCloud.Backup.RateLimitPartition";

    private enum Scope { None, Protocol, Tus, Packages, Restore }

    private static Scope Kind(HttpContext http)
    {
        var path = http.Request.Path;
        if (HttpMethods.IsOptions(http.Request.Method)) return Scope.None;
        // Before /api/backup: the downloads of a restore have a limit of their own.
        if (path.StartsWithSegments("/api/backup/device/restore/content", StringComparison.OrdinalIgnoreCase)) return Scope.Restore;
        if (path.StartsWithSegments("/api/backup", StringComparison.OrdinalIgnoreCase)) return Scope.Protocol;
        if (path.StartsWithSegments("/api/uploads", StringComparison.OrdinalIgnoreCase)) return Scope.Tus;
        if (path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsPatch(http.Request.Method)) return Scope.Tus;
        if (path.StartsWithSegments("/api/agent-releases/packages", StringComparison.OrdinalIgnoreCase)) return Scope.Packages;
        return Scope.None;
    }
}

/// <summary>
/// The limiters of <see cref="RequestLimitsExtensions"/>. Their timers (idle cleanup, window replenishment) are created without the ambient
/// <see cref="ExecutionContext"/>: a timer created inside a request or at start-up would capture it and keep the whole Host reachable after it is disposed.
/// </summary>
public sealed class BackupRequestLimiters : IDisposable
{
    public PartitionedRateLimiter<HttpContext> Protocol { get; }
    public PartitionedRateLimiter<HttpContext> Tus { get; }
    public PartitionedRateLimiter<HttpContext> Interactive { get; }
    public PartitionedRateLimiter<HttpContext> Packages { get; }
    public PartitionedRateLimiter<HttpContext> Restore { get; }

    public BackupRequestLimiters(IServiceProvider services)
    {
        using (ExecutionContext.SuppressFlow())
        {
            Protocol = Create(() => services.GetRequiredService<IBackupSettings>().Current.ProtocolRequestsPerMinute);
            Tus = Create(() => services.GetRequiredService<IBackupSettings>().Current.TusRequestsPerMinute);
            Interactive = Create(() => services.GetRequiredService<IIngestSettings>().Current.InteractiveTusRequestsPerMinute);
            Packages = Create(() => services.GetRequiredService<IBackupSettings>().Current.AgentPackageDownloadsPerMinute);
            Restore = Create(() => services.GetRequiredService<IBackupSettings>().Current.RestoreRequestsPerMinute);
        }
    }

    public void Dispose()
    {
        Protocol.Dispose();
        Tus.Dispose();
        Interactive.Dispose();
        Packages.Dispose();
        Restore.Dispose();
    }

    private static PartitionedRateLimiter<HttpContext> Create(Func<int> limit) =>
        PartitionedRateLimiter.Create<HttpContext, Guid>(http =>
        {
            var id = (Guid)http.Items[RequestLimitsExtensions.PartitionKey]!;
            var permits = limit();
            return RateLimitPartition.Get(id, _ =>
            {
                using (ExecutionContext.SuppressFlow())
                    return new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permits, Window = RequestLimitsExtensions.Window, QueueLimit = 0, AutoReplenishment = true,
                    });
            });
        });
}
