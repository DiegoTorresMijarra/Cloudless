using Microsoft.AspNetCore.Builder;

namespace DeviceCloud.Api.Backup;

public static class RequestLimitsExtensions
{
    /// <summary>Per-Device limits of the protocol and of the uploads (issue 0126). Skeleton: it never limits.</summary>
    public static IApplicationBuilder UseBackupRequestLimits(this IApplicationBuilder app) => app.Use((http, next) => next(http));
}
