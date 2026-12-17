using System.Threading.RateLimiting;
using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DeviceCloud.Api.Backup;

public static class RequestLimitsExtensions
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Per-Device limits (issue 0126, backup.md 9; Q76): <c>ProtocolRequestsPerMinute</c> for <c>/api/backup/*</c> and
    /// <c>TusRequestsPerMinute</c> for <c>/uploads</c> (except PATCH, which has its own concurrency gate) and <c>/api/uploads/*</c>.
    /// Only Device Sessions are counted, so a request denied for its Session kind consumes no quota. It runs after authentication and after
    /// the version filter (a 426 consumes no quota). The limit is read from the validated settings when the partition of a Device is created.
    /// Rejections are <c>429 rate_limited</c> with <c>Retry-After</c>.
    /// </summary>
    public static IApplicationBuilder UseBackupRequestLimits(this IApplicationBuilder app)
    {
        var services = app.ApplicationServices;
        var protocol = PartitionedRateLimiter.Create<HttpContext, Guid>(http => Partition(http, services, s => s.ProtocolRequestsPerMinute));
        var tus = PartitionedRateLimiter.Create<HttpContext, Guid>(http => Partition(http, services, s => s.TusRequestsPerMinute));
        services.GetService<IHostApplicationLifetime>()?.ApplicationStopped.Register(() => { protocol.Dispose(); tus.Dispose(); });

        return app.Use(async (http, next) =>
        {
            var limiter = Kind(http) switch { Scope.Protocol => protocol, Scope.Tus => tus, _ => null };
            if (limiter is null || CurrentPrincipalMapper.TryMap(http.User) is not { Type: PrincipalType.Device, SessionKind: SessionKind.Device } principal)
            {
                await next(http);
                return;
            }
            http.Items[DeviceKey] = principal.PrincipalId;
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

    private const string DeviceKey = "DeviceCloud.Backup.RateLimitDevice";

    private enum Scope { None, Protocol, Tus }

    private static Scope Kind(HttpContext http)
    {
        var path = http.Request.Path;
        if (HttpMethods.IsOptions(http.Request.Method)) return Scope.None;
        if (path.StartsWithSegments("/api/backup", StringComparison.OrdinalIgnoreCase)) return Scope.Protocol;
        if (path.StartsWithSegments("/api/uploads", StringComparison.OrdinalIgnoreCase)) return Scope.Tus;
        if (path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsPatch(http.Request.Method)) return Scope.Tus;
        return Scope.None;
    }

    private static RateLimitPartition<Guid> Partition(HttpContext http, IServiceProvider services, Func<BackupSettingsSnapshot, int> limit)
    {
        var device = (Guid)http.Items[DeviceKey]!;
        var permits = limit(services.GetRequiredService<IBackupSettings>().Current);
        return RateLimitPartition.GetFixedWindowLimiter(device, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits, Window = Window, QueueLimit = 0, AutoReplenishment = true,
        });
    }
}
