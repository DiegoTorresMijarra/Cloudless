using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Health;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>Issue 0150 (backup.md 14.2). Only calls <see cref="GetBackupHealth"/>.</summary>
public static class BackupHealthEndpoints
{
    public static IEndpointRouteBuilder MapBackupHealthEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/admin/health/backup", async (bool? includeRevoked, HttpContext http, GetBackupHealth health, CancellationToken ct) =>
        {
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
            var result = await health.ExecuteAsync(principal, includeRevoked ?? false, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.IsOk ? Results.Json(result.Value!, ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
        }).RequireManageSession("backup.health.get");
        return routes;
    }
}
