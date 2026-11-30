using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Domain.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Admin;

/// <summary>Body of <c>POST /api/admin/users</c> (identity.md 10.4). <c>Role</c> is <c>user</c>, <c>admin</c> or <c>superadmin</c>.</summary>
public sealed record CreateUserRequest(string? UserName, string? DisplayName, string? Role);

public sealed record UserSummaryResponse(Guid Id, string UserName, string DisplayName, string Role, string Status);

/// <summary>The link of an Invitation: shown once, in the response that issues it.</summary>
public sealed record InvitationLinkResponse(string InvitationUrl, DateTimeOffset ExpiresAt);

public sealed record CreateUserResponse(UserSummaryResponse User, string InvitationUrl, DateTimeOffset ExpiresAt);

/// <summary>Maps an error code of the use cases to its HTTP status; shared by the endpoints of Identity.</summary>
internal static class ProblemResults
{
    public static IResult From(string? code, string? title = null, IReadOnlyList<string>? reasons = null)
    {
        var status = code switch
        {
            IdentityErrorCodes.InsufficientRole or IdentityErrorCodes.RoleNotAssignable or IdentityErrorCodes.UserNotManageable => StatusCodes.Status403Forbidden,
            IdentityErrorCodes.UsernameTaken or IdentityErrorCodes.UserNotPending => StatusCodes.Status409Conflict,
            IdentityErrorCodes.UserNotFound or IdentityErrorCodes.InvitationInvalid => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status400BadRequest,
        };
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (reasons is { Count: > 0 }) extensions["reasons"] = reasons;
        return Results.Problem(statusCode: status, title: title ?? code, extensions: extensions);
    }
}

public static class UserAdminEndpoints
{
    public static IEndpointRouteBuilder MapUserAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/admin/users", async (CreateUserRequest request, ICurrentPrincipalAccessor accessor, CreateUser useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(new CreateUserCommand(accessor.Current!.UserId, request.UserName, request.DisplayName, request.Role,
                http.Connection.RemoteIpAddress?.ToString()), ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);

            var user = result.User!;
            return Results.Created($"/api/admin/users/{user.Id}", new CreateUserResponse(
                new UserSummaryResponse(user.Id, user.UserName, user.DisplayName, user.Role, user.Status),
                result.Invitation!.Url, result.Invitation.ExpiresAt));
        }).RequireAdminOrAbove("user.create");

        routes.MapPost("/api/admin/users/{id:guid}/invitation", async (Guid id, ICurrentPrincipalAccessor accessor, ReissueActivationInvitation useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded
                ? Results.Created($"/api/admin/users/{id}", new InvitationLinkResponse(result.Invitation!.Url, result.Invitation.ExpiresAt))
                : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("invitation.reissue");

        return routes;
    }
}
