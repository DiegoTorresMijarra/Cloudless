using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Identity.Application.Login;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Authorization;

public sealed record AssignedSpaceResponse(Guid SpaceId, string Name, string Origin, DateTimeOffset? AssignedAt, Guid? ViaUserId);

public sealed record AssignedUserResponse(Guid UserId, string UserName, string Origin, DateTimeOffset AssignedAt);

public sealed record AdminAssignmentsResponse(IReadOnlyList<AssignedSpaceResponse> Spaces, IReadOnlyList<AssignedUserResponse> Users)
{
    public static AdminAssignmentsResponse From(AdminAssignmentsView view) => new(
        view.Spaces.Select(s => new AssignedSpaceResponse(s.SpaceId, s.Name, s.Origin, s.AssignedAt, s.ViaUserId)).ToList(),
        view.Users.Select(u => new AssignedUserResponse(u.UserId, u.UserName, u.Origin, u.AssignedAt)).ToList());
}

public sealed record AdminOfResponse(Guid AdminUserId, string UserName, string Origin);

/// <summary>Endpoints of the admin assignments (authorization.md 10.3, issue 0079). They only call <see cref="AdminAssignmentService"/>.</summary>
public static class AdminAssignmentEndpoints
{
    private const string Prefix = "/api/admin/admins/{adminId:guid}/assignments";

    public static IEndpointRouteBuilder MapAdminAssignmentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet(Prefix, async (Guid adminId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.ListAdminAssignmentsAsync(accessor.Current!, adminId, ct), v => Results.Ok(AdminAssignmentsResponse.From(v))))
            .RequireInteractiveSession("assignment.list");

        routes.MapPut(Prefix + "/spaces/{spaceId:guid}", async (Guid adminId, Guid spaceId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.AssignToAdminAsync(accessor.Current!, adminId, AssignmentTarget.Space(spaceId), ct), _ => Results.NoContent()))
            .RequireInteractiveSession("assignment.assign");

        routes.MapDelete(Prefix + "/spaces/{spaceId:guid}", async (Guid adminId, Guid spaceId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.UnassignFromAdminAsync(accessor.Current!, adminId, AssignmentTarget.Space(spaceId), ct), _ => Results.NoContent()))
            .RequireInteractiveSession("assignment.unassign");

        routes.MapPut(Prefix + "/users/{userId:guid}", async (Guid adminId, Guid userId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.AssignToAdminAsync(accessor.Current!, adminId, AssignmentTarget.User(userId), ct), _ => Results.NoContent()))
            .RequireInteractiveSession("assignment.assign");

        routes.MapDelete(Prefix + "/users/{userId:guid}", async (Guid adminId, Guid userId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.UnassignFromAdminAsync(accessor.Current!, adminId, AssignmentTarget.User(userId), ct), _ => Results.NoContent()))
            .RequireInteractiveSession("assignment.unassign");

        routes.MapGet("/api/admin/assignments", async (Guid? spaceId, Guid? userId, ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
        {
            if (spaceId.HasValue == userId.HasValue)
                return Problem(AssignmentErrors.InvalidQuery, null);
            var target = spaceId.HasValue ? AssignmentTarget.Space(spaceId.Value) : AssignmentTarget.User(userId!.Value);
            return Respond(await service.ListAdminsOfAsync(accessor.Current!, target, ct),
                v => Results.Ok(v.Select(a => new AdminOfResponse(a.AdminUserId, a.UserName, a.Origin))));
        }).RequireInteractiveSession("assignment.list_admins_of");

        routes.MapGet("/api/me/assignments", async (ICurrentPrincipalAccessor accessor, AdminAssignmentService service, CancellationToken ct) =>
            Respond(await service.ListMyAssignmentsAsync(accessor.Current!, ct), v => Results.Ok(AdminAssignmentsResponse.From(v))))
            .RequireInteractiveSession("assignment.list_mine");

        return routes;
    }

    private static IResult Respond<T>(AssignmentResult<T> result, Func<T, IResult> ok) =>
        result.Succeeded ? ok(result.Value!) : Problem(result.Error!, result.ViaUserId);

    private static IResult Problem(string code, Guid? viaUserId)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (viaUserId is { } via)
            extensions["viaUserId"] = via;
        return Results.Problem(statusCode: StatusOf(code), title: code, extensions: extensions);
    }

    internal static int StatusOf(string code) => code switch
    {
        AssignmentErrors.InsufficientRole or AssignmentErrors.SuperadminRequired or AssignmentErrors.InteractiveSessionRequired => StatusCodes.Status403Forbidden,
        AssignmentErrors.UserNotFound or AssignmentErrors.SpaceNotFound or AssignmentErrors.AssignmentNotFound => StatusCodes.Status404NotFound,
        AssignmentErrors.NotAnAdmin or AssignmentErrors.TargetNotAssignable or AssignmentErrors.SpaceDeleting
            or AssignmentErrors.SpaceReachableViaUser => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest, // invalid_query
    };
}
