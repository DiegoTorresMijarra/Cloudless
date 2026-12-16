using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Host.Storage;

/// <summary>
/// Turns <see cref="StorageBusyException"/> (the retries of the unit of work ran out, storage.md section 6.4) into
/// <c>503 storage_busy</c> with <c>Retry-After</c>, so that every Storage endpoint answers the same way (issue 0044). It also turns
/// <see cref="AuthorizationBusyException"/> (the path of a Node kept changing while it was authorized, issue 0077) into <c>503 authorization_busy</c>
/// and <see cref="BackupBusyException"/> (the retries of the Backup unit of work ran out) into <c>503 backup_busy</c> with <c>Retry-After: 5</c>.
/// </summary>
public static class StorageBusyMiddleware
{
    /// <summary>Seconds the client is asked to wait before repeating the request.</summary>
    public const int RetryAfterSeconds = 1;

    /// <summary>Seconds after <c>503 backup_busy</c> (same value as the Job endpoints).</summary>
    public const int BackupRetryAfterSeconds = 5;

    public static IApplicationBuilder UseStorageBusyMapping(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (StorageBusyException) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await context.Response.WriteAsJsonAsync(new { code = StorageBusyException.Code });
            }
            catch (BackupBusyException) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = BackupRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await context.Response.WriteAsJsonAsync(new { code = BackupBusyException.Code });
            }
            catch (AuthorizationBusyException e) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(e.RetryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await context.Response.WriteAsJsonAsync(new { code = AuthorizationBusyException.Code });
            }
        });
}
