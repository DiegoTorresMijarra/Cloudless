using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.PendingDeletions;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class PendingDeletionEndpoints
{
    private sealed record ConfirmRequest(bool? Confirm);

    /// <summary>Issue 0121: the owner lists, reads, confirms or rejects the mass deletions a Run retained (backup.md 6.6).</summary>
    public static IEndpointRouteBuilder MapBackupPendingDeletionEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/backup/jobs/{id:guid}/pending-deletions", async (Guid id, HttpContext http, QueryPendingDeletions useCase, CancellationToken ct) =>
            {
                var result = await useCase.ListAsync(Principal(http), id, Address(http), ct);
                return result.IsOk ? Results.Json(result.Value!.Select(ToSummary).ToList(), ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireManageSession("backup.pendingdeletions.list");

        routes.MapGet("/api/backup/pending-deletions/{id:guid}", async (Guid id, int? offset, int? limit, HttpContext http, QueryPendingDeletions useCase, CancellationToken ct) =>
            {
                var result = await useCase.GetAsync(Principal(http), id, offset ?? 0, limit ?? 100, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var d = result.Value!;
                var s = d.Summary;
                return Results.Json(new
                {
                    s.Id, s.State, s.FileCount, s.CreatedAt, s.ExpiresAt, s.DecidedAt,
                    Items = d.Items.Select(i => new { i.NodeId, i.Source, i.Path }).ToList(),
                }, ProtocolJson.Options);
            })
            .RequireManageSession("backup.pendingdeletions.get");

        routes.MapPost("/api/backup/pending-deletions/{id:guid}/confirm", async (Guid id, HttpContext http, ConfirmPendingDeletion useCase, CancellationToken ct) =>
            {
                ConfirmRequest? body = null;
                try { if (http.Request.HasJsonContentType()) body = await http.Request.ReadFromJsonAsync<ConfirmRequest>(ProtocolJson.Options, ct); }
                catch (System.Text.Json.JsonException) { return JobEndpoints.Problem("invalid_request"); }
                var result = await useCase.ExecuteAsync(Principal(http), id, body?.Confirm == true, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                return Results.Json(new
                {
                    result.Value!.Trashed,
                    Skipped = result.Value.Skipped.Select(x => new { x.NodeId, x.Reason }).ToList(),
                }, ProtocolJson.Options);
            })
            .RequireManageSession("backup.pendingdeletions.confirm");

        routes.MapPost("/api/backup/pending-deletions/{id:guid}/reject", async (Guid id, HttpContext http, RejectPendingDeletion useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), id, Address(http), ct);
                return result.IsOk ? Results.NoContent() : JobEndpoints.Problem(result.Code!);
            })
            .RequireManageSession("backup.pendingdeletions.reject");

        return routes;
    }

    private static object ToSummary(PendingDeletionSummary s) => new { s.Id, s.State, s.FileCount, s.CreatedAt, s.ExpiresAt };

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
