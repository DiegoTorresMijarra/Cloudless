using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>Issue 0123 (backup.md 6.12): the superadmin starts a maintenance job of Backup and reads the latest records of each.</summary>
public static class BackupMaintenanceEndpoints
{
    public static IEndpointRouteBuilder MapBackupMaintenanceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/admin/backup/maintenance/{kind}", async (string kind, HttpContext http, MaintenanceAdministration useCase, CancellationToken ct) =>
            {
                var result = await useCase.RunNowAsync(Principal(http), kind, Address(http), ct);
                return result.IsOk
                    ? Results.Accepted($"/api/admin/backup/maintenance?kind={kind}", new { RunId = result.Value })
                    : JobEndpoints.Problem(result.Code!);
            })
            .RequireManageSession("backup.maintenance.run");

        routes.MapGet("/api/admin/backup/maintenance", async (string? kind, HttpContext http, MaintenanceAdministration useCase, CancellationToken ct) =>
            {
                var result = await useCase.ListAsync(Principal(http), kind, Address(http), ct);
                return result.IsOk ? Results.Json(result.Value!, ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireManageSession("backup.maintenance.list");

        return routes;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
