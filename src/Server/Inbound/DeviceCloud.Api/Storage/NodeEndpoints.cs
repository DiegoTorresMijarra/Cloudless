using DeviceCloud.Identity.Contracts;
using System.Text.Json.Serialization;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Body of <c>POST /api/nodes/{id}/folders</c>.</summary>
public sealed record CreateFolderRequest(string? Name);

/// <summary>Body of <c>PATCH /api/nodes/{id}</c>: rename, move, or both. <c>Confirm</c> accepts a stricter versioning policy at the destination.</summary>
public sealed record UpdateNodeRequest(string? Name, Guid? ParentId, bool? Confirm);

/// <summary>A segment of the path: <c>{id, name}</c>, or <c>{"hidden": true}</c> for a run of ancestors the principal cannot read.</summary>
public sealed record PathItemDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Hidden = null);

public sealed record CurrentVersionDto(Guid VersionId, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt);

/// <summary>A Node with its path (storage.md 9.2). <c>Current</c> only for a <c>File</c> with a current Version.</summary>
public sealed record NodeResponse(Guid Id, Guid SpaceId, Guid? ParentId, string Kind, string Name, Guid? DeviceId, string State,
    IReadOnlyList<PathItemDto> Path, CurrentVersionDto? Current, VersioningDto EffectiveVersioning, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    Guid? InheritedFromNodeId = null)
{
    public static NodeResponse From(NodeView v) => new(v.Id, v.SpaceId, v.ParentId, v.Kind, v.Name, v.DeviceId, v.State,
        v.Path.Select(p => new PathItemDto(p.Id, p.Name, p.IsHidden ? true : null)).ToList(), CurrentOf(v.Current),
        new VersioningDto(v.EffectiveVersioning.Enabled, v.EffectiveVersioning.MaxVersions, v.EffectiveVersioning.MaxAgeDays), v.CreatedAt, v.UpdatedAt, v.InheritedFromNodeId);

    internal static CurrentVersionDto? CurrentOf(CurrentVersionView? c) => c is null ? null : new CurrentVersionDto(c.VersionId, c.Size, c.SourceMTime, c.UploadedAt);
}

public sealed record ChildResponse(Guid Id, string Kind, string Name, Guid? DeviceId, DateTimeOffset UpdatedAt, CurrentVersionDto? Current);

/// <summary>A page of children. <c>NextCursor</c> is null on the last page.</summary>
public sealed record ChildrenResponse(IReadOnlyList<ChildResponse> Items, string? NextCursor);

public sealed record SearchCurrentDto(long Size, DateTimeOffset UploadedAt);

public sealed record SearchResultResponse(Guid Id, string Kind, string Name, Guid? ParentId, IReadOnlyList<PathItemDto> Path, SearchCurrentDto? Current);

/// <summary>A page of search results. <c>NextCursor</c> is null on the last page.</summary>
public sealed record SearchResponse(IReadOnlyList<SearchResultResponse> Items, string? NextCursor);

/// <summary>Answer of <c>GET /api/storage/limits</c>.</summary>
public sealed record StorageLimitsResponse(int SearchMinChars, int ZipMaxFiles, long ZipMaxBytes);

/// <summary>Answer of <c>DELETE /api/nodes/{id}</c> (storage.md 9.2): <c>NodeCount</c> includes the trash root.</summary>
public sealed record TrashedNodeResponse(Guid TrashRootId, int NodeCount, DateTimeOffset ExpiresAt);

/// <summary>A trash root. <c>OriginalPath</c> is <c>/Fotos/2026</c>; <c>SizeBytes</c> adds the Versions of the whole subtree.</summary>
public sealed record TrashEntryResponse(Guid NodeId, string Name, string Kind, string OriginalPath, DateTimeOffset TrashedAt, VersionAuthorDto? TrashedBy,
    DateTimeOffset ExpiresAt, long SizeBytes);

public sealed record TrashResponse(IReadOnlyList<TrashEntryResponse> Items, string? NextCursor);

/// <summary>Body of <c>POST /api/trash/{nodeId}/restore</c>. Without <c>NewName</c> the Node keeps the name it had.</summary>
public sealed record RestoreRequest(string? NewName);

/// <summary>Answer of <c>POST /api/spaces/{id}/trash/empty</c>.</summary>
public sealed record EmptiedTrashResponse(int PurgedRoots);

public sealed record PathLookupRequest(IReadOnlyList<string?>? Paths);

/// <summary>One entry of <c>POST /api/nodes/{id}/path-lookup</c>; what does not apply is left out.</summary>
public sealed record PathLookupResult(
    string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? NodeId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Size,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SourceMTime)
{
    public static PathLookupResult From(PathLookupEntry e) => new(e.Path, e.Status, e.Error, e.NodeId, e.Size, e.SourceMTime);
}

public sealed record PathLookupResponse(IReadOnlyList<PathLookupResult> Results);

public static class NodeEndpoints
{
    public static IEndpointRouteBuilder MapNodeEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/nodes/{id:guid}/search", (Guid id, string? q, int? limit, string? cursor, ICurrentPrincipalAccessor accessor, SearchNodes search,
                HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var page = await search.SearchAsync(accessor.Current!, id, q, limit, cursor, Source(http), ct);
                return Results.Ok(new SearchResponse(page.Items.Select(i => new SearchResultResponse(i.Id, i.Kind, i.Name, i.ParentId,
                    i.Path.Select(p => new PathItemDto(p.Id, p.Name, p.IsHidden ? true : null)).ToList(),
                    i.Current is null ? null : new SearchCurrentDto(i.Current.Size, i.Current.UploadedAt))).ToList(), page.NextCursor));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapGet("/api/storage/limits", (GetStorageLimits useCase) =>
        {
            var limits = useCase.Get();
            return Results.Ok(new StorageLimitsResponse(limits.SearchMinChars, limits.ZipMaxFiles, limits.ZipMaxBytes));
        }).RequireInteractiveSession("storage.limits");

        routes.MapGet("/api/nodes/{id:guid}", (Guid id, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(NodeResponse.From(await useCases.GetAsync(accessor.Current!, id, Source(http), ct))))).RequireCurrentPrincipal().HideUnreadable();

        routes.MapGet("/api/nodes/{id:guid}/children", (Guid id, int? limit, string? cursor, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var page = await useCases.ListChildrenAsync(accessor.Current!, id, limit, cursor, Source(http), ct);
                return Results.Ok(new ChildrenResponse(
                    page.Items.Select(c => new ChildResponse(c.Id, c.Kind, c.Name, c.DeviceId, c.UpdatedAt, NodeResponse.CurrentOf(c.Current))).ToList(), page.NextCursor));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapPost("/api/nodes/{id:guid}/folders", (Guid id, CreateFolderRequest request, ICurrentPrincipalAccessor accessor, NodeUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var view = await useCases.CreateFolderAsync(accessor.Current!, id, request.Name, Source(http), ct);
                return Results.Created($"/api/nodes/{view.Id}", NodeResponse.From(view));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapPost("/api/nodes/{id:guid}/path-lookup", (Guid id, PathLookupRequest request, ICurrentPrincipalAccessor accessor, NodePathLookup useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var entries = await useCases.LookupAsync(accessor.Current!, id, request.Paths, Source(http), ct);
                return Results.Ok(new PathLookupResponse(entries.Select(PathLookupResult.From).ToList()));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapPatch("/api/nodes/{id:guid}", (Guid id, UpdateNodeRequest request, ICurrentPrincipalAccessor accessor, NodeMoves useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                // A move asks for confirmation only when it would destroy: a client that must be approved cannot give it (Q160).
                var mustApprove = accessor.Current!.MustApproveOutOfBand();
                try
                {
                    await useCases.UpdateAsync(accessor.Current!, id, new UpdateNodeCommand(request.Name, request.ParentId, !mustApprove && (request.Confirm ?? false)), Source(http), ct);
                }
                catch (NodeException e) when (mustApprove && e.Code == NodeErrorCodes.ConfirmationRequired)
                {
                    return OutOfBandApprovalRule.Refusal();
                }

                return Results.NoContent();
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapDelete("/api/nodes/{id:guid}", (Guid id, ICurrentPrincipalAccessor accessor, NodeTrash trash, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var result = await trash.TrashAsync(accessor.Current!, id, Source(http), ct);
                return Results.Ok(new TrashedNodeResponse(result.TrashRootId, result.NodeCount, result.ExpiresAt));
            })).RequireCurrentPrincipal().RequireApprovalForNode().HideUnreadable();

        routes.MapGet("/api/spaces/{id:guid}/trash", (Guid id, int? limit, string? cursor, ICurrentPrincipalAccessor accessor, NodeTrash trash, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var page = await trash.ListAsync(accessor.Current!, id, limit, cursor, ct);
                return Results.Ok(new TrashResponse(
                    page.Items.Select(e => new TrashEntryResponse(e.NodeId, e.Name, e.Kind, e.OriginalPath, e.TrashedAt,
                        e.TrashedBy is null ? null : new VersionAuthorDto(e.TrashedBy.Type, e.TrashedBy.Id, e.TrashedBy.UserId), e.ExpiresAt, e.SizeBytes)).ToList(),
                    page.NextCursor));
            })).RequireCurrentPrincipal();

        routes.MapPost("/api/trash/{nodeId:guid}/restore", (Guid nodeId, RestoreRequest? request, ICurrentPrincipalAccessor accessor, NodeTrash trash, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await trash.RestoreAsync(accessor.Current!, nodeId, request?.NewName, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal().HideUnreadable("nodeId");

        // Purge by hand: {confirm:true} in the body (or ?confirm=true). Without it, 409 confirmation_required.
        routes.MapDelete("/api/trash/{nodeId:guid}", (Guid nodeId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ConfirmRequest? request, bool? confirm,
            ICurrentPrincipalAccessor accessor, PurgeTrash purge, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await purge.PurgeNodeAsync(accessor.Current!, nodeId, request?.Confirm ?? confirm ?? false, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal().RequireApprovalForNode("nodeId").HideUnreadable("nodeId");

        routes.MapPost("/api/spaces/{id:guid}/trash/empty", (Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ConfirmRequest? request, bool? confirm,
            ICurrentPrincipalAccessor accessor, PurgeTrash purge, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var result = await purge.EmptyAsync(accessor.Current!, id, request?.Confirm ?? confirm ?? false, Source(http), ct);
                return Results.Ok(new EmptiedTrashResponse(result.PurgedRoots));
            })).RequireCurrentPrincipal().RequireApprovalForSpace().HideUnreadable(notFoundCode: "space_not_found");

        return routes.MapVersioningEndpoints();
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
