using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Body of <c>POST /api/nodes/{id}/folders</c>.</summary>
public sealed record CreateFolderRequest(string? Name);

/// <summary>Body of <c>PATCH /api/nodes/{id}</c>: rename, move, or both. <c>Confirm</c> accepts a stricter versioning policy at the destination.</summary>
public sealed record UpdateNodeRequest(string? Name, Guid? ParentId, bool? Confirm);

public sealed record PathItemDto(Guid Id, string Name);

public sealed record CurrentVersionDto(Guid VersionId, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt);

/// <summary>A Node with its path (storage.md 9.2). <c>Current</c> only for a <c>File</c> with a current Version.</summary>
public sealed record NodeResponse(Guid Id, Guid SpaceId, Guid? ParentId, string Kind, string Name, Guid? DeviceId, string State,
    IReadOnlyList<PathItemDto> Path, CurrentVersionDto? Current, VersioningDto EffectiveVersioning, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    Guid? InheritedFromNodeId = null)
{
    public static NodeResponse From(NodeView v) => new(v.Id, v.SpaceId, v.ParentId, v.Kind, v.Name, v.DeviceId, v.State,
        v.Path.Select(p => new PathItemDto(p.Id, p.Name)).ToList(), CurrentOf(v.Current),
        new VersioningDto(v.EffectiveVersioning.Enabled, v.EffectiveVersioning.MaxVersions, v.EffectiveVersioning.MaxAgeDays), v.CreatedAt, v.UpdatedAt, v.InheritedFromNodeId);

    internal static CurrentVersionDto? CurrentOf(CurrentVersionView? c) => c is null ? null : new CurrentVersionDto(c.VersionId, c.Size, c.SourceMTime, c.UploadedAt);
}

public sealed record ChildResponse(Guid Id, string Kind, string Name, Guid? DeviceId, DateTimeOffset UpdatedAt, CurrentVersionDto? Current);

/// <summary>A page of children. <c>NextCursor</c> is null on the last page.</summary>
public sealed record ChildrenResponse(IReadOnlyList<ChildResponse> Items, string? NextCursor);

public static class NodeEndpoints
{
    public static IEndpointRouteBuilder MapNodeEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/nodes/{id:guid}", (Guid id, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(NodeResponse.From(await useCases.GetAsync(accessor.Current!, id, Source(http), ct))))).RequireCurrentPrincipal();

        routes.MapGet("/api/nodes/{id:guid}/children", (Guid id, int? limit, string? cursor, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var page = await useCases.ListChildrenAsync(accessor.Current!, id, limit, cursor, Source(http), ct);
                return Results.Ok(new ChildrenResponse(
                    page.Items.Select(c => new ChildResponse(c.Id, c.Kind, c.Name, c.DeviceId, c.UpdatedAt, NodeResponse.CurrentOf(c.Current))).ToList(), page.NextCursor));
            })).RequireCurrentPrincipal();

        routes.MapPost("/api/nodes/{id:guid}/folders", (Guid id, CreateFolderRequest request, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var view = await useCases.CreateFolderAsync(accessor.Current!, id, request.Name, Source(http), ct);
                return Results.Created($"/api/nodes/{view.Id}", NodeResponse.From(view));
            })).RequireCurrentPrincipal();

        routes.MapPatch("/api/nodes/{id:guid}", (Guid id, UpdateNodeRequest request, ICurrentPrincipalAccessor accessor, NodeMoves useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await useCases.UpdateAsync(accessor.Current!, id, new UpdateNodeCommand(request.Name, request.ParentId, request.Confirm ?? false), Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        return routes.MapVersioningEndpoints();
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
