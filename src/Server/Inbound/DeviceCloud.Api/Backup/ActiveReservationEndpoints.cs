using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>Issue 0149 (backup.md 14.1): <c>GET /api/admin/backup/active-reservations</c>, the Runs that hold quota.</summary>
public static class BackupActiveReservationEndpoints
{
    public static IEndpointRouteBuilder MapBackupActiveReservationEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/admin/backup/active-reservations", async (Guid? spaceId, Guid? userId, HttpContext http, ListActiveReservations useCase, CancellationToken ct) =>
            {
                var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
                var result = await useCase.ExecuteAsync(principal, spaceId, userId, http.Connection.RemoteIpAddress?.ToString(), ct);
                return result.IsOk ? Results.Json(result.Value!, ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireManageSession("backup.reservations.list");

        return routes;
    }
}
