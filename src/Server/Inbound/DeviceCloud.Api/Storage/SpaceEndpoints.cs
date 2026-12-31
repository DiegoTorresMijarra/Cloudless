using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Versioning policy of a Space in a request or response (storage.md 2.5).</summary>
public sealed record VersioningDto(bool Enabled, int? MaxVersions, int? MaxAgeDays);

/// <summary>Body of <c>POST /api/spaces</c>. Without <c>Versioning</c> or <c>TrashDays</c> the defaults of the installation apply.</summary>
public sealed record CreateSpaceRequest(string? Name, Guid? OwnerUserId, VersioningDto? Versioning, int? TrashDays, long? QuotaBytes);

/// <summary>Body of <c>PATCH /api/spaces/{id}</c>: only the fields that are present change.</summary>
public sealed record UpdateSpaceRequest(string? Name, int? TrashDays);

/// <summary>Body of <c>PUT /api/spaces/{id}/quota</c>. Null removes the limit.</summary>
public sealed record SetSpaceQuotaRequest(long? QuotaBytes);

/// <summary>Body of <c>PUT /api/spaces/{id}/owner</c>.</summary>
public sealed record ChangeSpaceOwnerRequest(Guid? OwnerUserId);

/// <summary>Body of <c>DELETE /api/spaces/{id}</c> (issue 0068): the exact name of the Space, as confirmation. It can also come as <c>?confirmName=</c>.</summary>
public sealed record DeleteSpaceRequest(string? ConfirmName);

/// <summary>Body of <c>POST /api/admin/users/{id}/spaces/reassign</c>.</summary>
public sealed record ReassignUserSpacesRequest(Guid? ToUserId);

/// <summary>Response of the reassignment: the Spaces that changed owner.</summary>
public sealed record ReassignUserSpacesResponse(IReadOnlyList<Guid> ReassignedSpaceIds);

/// <summary>Usage of a Space against its quota (storage.md 9.1). <c>Percent</c> is capped at 100 and null without a quota.</summary>
public sealed record SpaceUsageDto(long UsedBytes, long? QuotaBytes, double? Percent, long ReservedBytes);

/// <summary>A Space (storage.md 9.1). <c>QuotaBytes</c> and <c>UsedBytes</c> stay at the root for the list; <c>Usage</c> groups them for the detail.</summary>
public sealed record SpaceResponse(Guid Id, string Name, string Kind, Guid OwnerUserId, Guid RootNodeId, long? QuotaBytes, long UsedBytes,
    DateTimeOffset? OwnerInactiveSince, SpaceUsageDto Usage, int TrashDays, VersioningDto Versioning, string State, DateTimeOffset CreatedAt, long ReservedBytes)
{
    public static SpaceResponse From(SpaceView v) => new(v.Id, v.Name, v.Kind, v.OwnerUserId, v.RootNodeId, v.QuotaBytes, v.UsedBytes,
        v.OwnerInactiveSince, new SpaceUsageDto(v.UsedBytes, v.QuotaBytes, v.UsedPercent, v.ReservedBytes), v.TrashDays,
        new VersioningDto(v.Versioning.Enabled, v.Versioning.MaxVersions, v.Versioning.MaxAgeDays), v.State, v.CreatedAt, v.ReservedBytes);
}

internal static class StorageProblemResults
{
    /// <summary>Seconds a client is asked to wait after <c>429 too_many_zip_downloads</c>.</summary>
    private const int ZipRetryAfterSeconds = 30;

    public static IResult From(string code, IReadOnlyDictionary<string, object?>? extra = null, string? detail = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (extra is not null)
            foreach (var (key, value) in extra)
                extensions[key] = value;
        var problem = Results.Problem(statusCode: StatusOf(code), title: code, detail: detail, extensions: extensions);
        return code == "too_many_zip_downloads" ? new RetryAfterResult(problem, ZipRetryAfterSeconds) : problem;
    }

    private sealed class RetryAfterResult(IResult inner, int seconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }

    private static int StatusOf(string code) => code switch
    {
        "space_not_manageable" or "user_not_manageable" or "node_action_denied" or "interactive_session_required" or "superadmin_required" or "cannot_take_ownership" or "owner_change_requires_superadmin" or "move_requires_superadmin" or "session_kind_not_allowed" or "out_of_band_approval_required" => StatusCodes.Status403Forbidden,
        "space_not_found" or "owner_not_found" or "node_not_found" or "user_not_found" or "version_not_found" or "maintenance_kind_not_found" or "thumbnail_not_available" or "content_ticket_invalid" => StatusCodes.Status404NotFound,
        "range_not_satisfiable" => StatusCodes.Status416RangeNotSatisfiable,
        "blob_missing" => StatusCodes.Status500InternalServerError,
        "name_conflict" or "node_in_trash" or "device_root_cross_space_move" or "move_too_large" or "root_node_immutable" or "confirmation_required" or "space_name_taken" or "owner_not_active" or "personal_space_owner_fixed" or "space_deleting" or "personal_space_in_use" or "concurrent_update" or "space_owner_changed" or "user_not_deactivated" or "target_not_active" or "same_user" or "not_in_trash" or "not_a_trash_root" or "parent_in_trash" or "device_root_conflict" or "device_root_in_trash" or "purge_in_progress" or "version_already_current" or "cannot_delete_current_version" or "maintenance_already_running" => StatusCodes.Status409Conflict,
        "quota_exceeded" => StatusCodes.Status507InsufficientStorage,
        "zip_too_large" or "zip_scan_limit_exceeded" => StatusCodes.Status413PayloadTooLarge,
        "too_many_zip_downloads" => StatusCodes.Status429TooManyRequests,
        _ => StatusCodes.Status400BadRequest,
    };

    /// <summary>Runs a use case and turns its domain failures into Problem Details with the stable <c>code</c>.</summary>
    public static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (SpaceException e)
        {
            return From(e.Code);
        }
        catch (DeviceCloud.Storage.Application.Nodes.NodeException e)
        {
            // Only an error with a text for the user carries it: the message of the others is the code or an internal English explanation.
            var detail = e.Code is "zip_too_large" or "zip_scan_limit_exceeded" or "too_many_zip_downloads" ? e.Message : null;
            return From(e.Code, e.Extensions, detail);
        }
        catch (StorageConcurrencyException)
        {
            return From("concurrent_update");
        }
    }
}

public static class SpaceEndpoints
{
    public static IEndpointRouteBuilder MapSpaceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/spaces", (CreateSpaceRequest request, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var versioning = request.Versioning is { } v ? new VersioningInput(v.Enabled, v.MaxVersions, v.MaxAgeDays) : null;
                var view = await useCases.CreateAsync(accessor.Current!,
                    new CreateSpaceCommand(request.Name, request.OwnerUserId ?? Guid.Empty, versioning, request.TrashDays, request.QuotaBytes), Source(http), ct);
                return Results.Created($"/api/spaces/{view.Id}", SpaceResponse.From(view));
            })).RequireCurrentPrincipal();

        routes.MapGet("/api/spaces", (Guid? ownerUserId, bool? ownerInactive, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok((await useCases.ListAsync(accessor.Current!, ownerUserId, ownerInactive, Source(http), ct)).Select(SpaceResponse.From)))).RequireCurrentPrincipal();

        routes.MapGet("/api/spaces/{id:guid}", (Guid id, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(SpaceResponse.From(await useCases.GetAsync(accessor.Current!, id, Source(http), ct))))).RequireCurrentPrincipal().HideUnreadable(notFoundCode: "space_not_found");

        routes.MapPatch("/api/spaces/{id:guid}", (Guid id, UpdateSpaceRequest request, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await useCases.UpdateAsync(accessor.Current!, id, new UpdateSpaceCommand(request.Name, request.TrashDays), Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        routes.MapPut("/api/spaces/{id:guid}/quota", (Guid id, SetSpaceQuotaRequest request, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await useCases.SetQuotaAsync(accessor.Current!, id, request.QuotaBytes, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        routes.MapPut("/api/spaces/{id:guid}/owner", (Guid id, ChangeSpaceOwnerRequest request, ICurrentPrincipalAccessor accessor, SpaceUseCases useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await useCases.ChangeOwnerAsync(accessor.Current!, id, request.OwnerUserId ?? Guid.Empty, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        // Marks the Space as Deleting and answers 202: the purge runs in the background (maintenance job space-deletion).
        routes.MapDelete("/api/spaces/{id:guid}", (Guid id, [Microsoft.AspNetCore.Mvc.FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] DeleteSpaceRequest? request, string? confirmName,
            ICurrentPrincipalAccessor accessor, SpaceDeletion deletion, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await deletion.DeleteAsync(accessor.Current!, id, request?.ConfirmName ?? confirmName, Source(http), ct);
                return Results.Accepted();
            })).RequireCurrentPrincipal();

        routes.MapPost("/api/admin/users/{id:guid}/spaces/reassign", (Guid id, ReassignUserSpacesRequest request, ICurrentPrincipalAccessor accessor, ReassignUserSpaces useCase, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(new ReassignUserSpacesResponse(await useCase.ReassignAsync(accessor.Current!, id, request.ToUserId ?? Guid.Empty, Source(http), ct))))).RequireCurrentPrincipal();

        return routes;
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
