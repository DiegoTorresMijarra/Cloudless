using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Groups;
using DeviceCloud.Identity.Application.Login;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Authorization;

public sealed record CreateGroupRequest(string? Name, Guid? ManagedByAdminUserId);

public sealed record RenameGroupRequest(string? Name);

public sealed record DeleteGroupRequest(bool? Confirm);

public sealed record GroupItemResponse(Guid Id, string Name, Guid? ManagedByAdminUserId, int MemberCount);

public sealed record GroupPageResponse(IReadOnlyList<GroupItemResponse> Items, string? NextCursor);

public sealed record GroupMemberResponse(Guid UserId, string UserName, string DisplayName);

public sealed record GroupDetailResponse(Guid Id, string Name, Guid? ManagedByAdminUserId, IReadOnlyList<GroupMemberResponse> Members);

/// <summary>Endpoints of the flat user groups (authorization.md 10.2, issue 0083). They only call <see cref="GroupService"/>.</summary>
public static class GroupEndpoints
{
    private const string Prefix = "/api/admin/groups";

    public static IEndpointRouteBuilder MapGroupEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet(Prefix, async (string? q, string? cursor, int? limit, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.ListGroupsAsync(accessor.Current!, q, cursor, limit ?? 50, ct),
                p => Results.Ok(new GroupPageResponse(p.Items.Select(g => new GroupItemResponse(g.Id, g.Name, g.ManagedByAdminUserId, g.MemberCount)).ToList(), p.NextCursor))))
            .RequireInteractiveSession("group.list");

        routes.MapPost(Prefix, async (CreateGroupRequest? body, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.CreateGroupAsync(accessor.Current!, body?.Name, body?.ManagedByAdminUserId, ct),
                v => Results.Created($"{Prefix}/{v.Id}", v)))
            .RequireInteractiveSession("group.create");

        routes.MapGet(Prefix + "/{id:guid}", async (Guid id, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.GetGroupAsync(accessor.Current!, id, ct),
                v => Results.Ok(new GroupDetailResponse(v.Id, v.Name, v.ManagedByAdminUserId,
                    v.Members.Select(m => new GroupMemberResponse(m.UserId, m.UserName, m.DisplayName)).ToList()))))
            .RequireInteractiveSession("group.get");

        routes.MapPatch(Prefix + "/{id:guid}", async (Guid id, RenameGroupRequest? body, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.RenameGroupAsync(accessor.Current!, id, body?.Name, ct), _ => Results.NoContent()))
            .RequireInteractiveSession("group.rename");

        routes.MapDelete(Prefix + "/{id:guid}", async (Guid id, [FromBody] DeleteGroupRequest? body, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.DeleteGroupAsync(accessor.Current!, id, body?.Confirm ?? false, ct), _ => Results.NoContent()))
            .RequireInteractiveSession("group.delete");

        routes.MapPut(Prefix + "/{id:guid}/members/{userId:guid}", async (Guid id, Guid userId, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.AddGroupMemberAsync(accessor.Current!, id, userId, ct), _ => Results.NoContent()))
            .RequireInteractiveSession("group.add_member");

        routes.MapDelete(Prefix + "/{id:guid}/members/{userId:guid}", async (Guid id, Guid userId, ICurrentPrincipalAccessor accessor, GroupService service, CancellationToken ct) =>
            Respond(await service.RemoveGroupMemberAsync(accessor.Current!, id, userId, ct), _ => Results.NoContent()))
            .RequireInteractiveSession("group.remove_member");

        return routes;
    }

    private static IResult Respond<T>(GroupResult<T> result, Func<T, IResult> ok) =>
        result.Succeeded ? ok(result.Value!) : Problem(result.Error!, result.AceCount);

    private static IResult Problem(string code, int? aceCount)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (aceCount is { } count)
            extensions["aceCount"] = count;
        return Results.Problem(statusCode: StatusOf(code), title: code, extensions: extensions);
    }

    internal static int StatusOf(string code) => code switch
    {
        AssignmentErrors.InsufficientRole or AssignmentErrors.InteractiveSessionRequired or GroupErrors.GroupNotManageable or GroupErrors.UserNotManageable
            or GroupErrors.CannotAddSelf or GroupErrors.CannotRemoveSelf => StatusCodes.Status403Forbidden,
        GroupErrors.GroupNotFound or AssignmentErrors.UserNotFound => StatusCodes.Status404NotFound,
        GroupErrors.GroupNameTaken or AssignmentErrors.NotAnAdmin or GroupErrors.UserNotActive
            or GroupErrors.ConfirmationRequired => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest, // invalid_group_name, invalid_cursor
    };
}
