using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class BackupRestoreEndpoints
{
    /// <summary>Issue 0184: what the calling Device can restore of its own DeviceRoots (protocolo-backup.md 8.3).</summary>
    public static IEndpointRouteBuilder MapBackupRestoreEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/backup/device/restore/roots", async (HttpContext http, ListRestoreRoots useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), http.Connection.RemoteIpAddress?.ToString(), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                return Results.Json(new RestoreRootsResponse([.. result.Value!.Select(r => new DeviceRootDto(r.NodeId, r.Name, r.SpaceId, r.SpaceName, r.SpaceKind))]),
                    ProtocolJson.Options);
            })
            .RequireDeviceSession("backup.restore.roots");

        routes.MapPost("/api/backup/device/restore/listing", async (HttpContext http, ListRestoreEntries useCase, CancellationToken ct) =>
            {
                RestoreListingRequest? body;
                try { body = http.Request.HasJsonContentType() ? await http.Request.ReadFromJsonAsync<RestoreListingRequest>(ProtocolJson.Options, ct) : null; }
                catch (System.Text.Json.JsonException) { body = null; }
                if (body is null) return JobEndpoints.Problem("invalid_request");

                var query = new RestoreListingQuery(body.RootNodeId, body.Path, body.Recursive, body.At, body.IncludeTrash, body.Cursor, body.Limit);
                var result = await useCase.ExecuteAsync(Principal(http), query, http.Connection.RemoteIpAddress?.ToString(), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var v = result.Value!;
                return Results.Json(new RestoreListingResponse(new RestoreBaseDto(v.BaseNodeId, KindOf(v.BaseKind), v.BasePath),
                    [.. v.Items.Select(ToDto)], v.NextCursor), ProtocolJson.Options);
            })
            .RequireDeviceSession("backup.restore.listing");

        routes.MapGet("/api/backup/device/restore/files/{nodeId:guid}/versions",
                async (Guid nodeId, bool? includeTrash, HttpContext http, ListRestoreVersions useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), nodeId, includeTrash ?? false, http.Connection.RemoteIpAddress?.ToString(), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var v = result.Value!;
                return Results.Json(new RestoreVersionsResponse(v.NodeId, v.Path, v.Trashed, [.. v.Versions.Select(x => new RestoreVersionDto(
                    x.VersionId, x.Size, ContentHash.Prefix + x.Sha256, x.SourceMTime, x.UploadedAt, x.IsCurrent, x.DeviceId))]), ProtocolJson.Options);
            })
            .RequireDeviceSession("backup.restore.versions");

        routes.MapGet("/api/backup/device/restore/content/{versionId:guid}",
                async (Guid versionId, HttpContext http, OpenRestoreContent useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), versionId, null, http.Connection.RemoteIpAddress?.ToString(), ct);
                return JobEndpoints.Problem(result.Code ?? "not_implemented");
            })
            .RequireDeviceSession("backup.restore.content");
        return routes;
    }

    private static RestoreEntryDto ToDto(RestoreEntry e) => new(e.NodeId, e.RelativePath, KindOf(e.Kind), e.Size,
        e.Sha256 is null ? null : ContentHash.Prefix + e.Sha256, e.SourceMTime, e.VersionId, e.VersionCount, e.Trashed, e.TrashedAt);

    /// <summary>The kind as every REST answer writes it: <c>folder</c>, <c>file</c>, <c>deviceroot</c>.</summary>
    private static string KindOf(StorageNodeKind kind) => kind.ToString().ToLowerInvariant();

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
}
