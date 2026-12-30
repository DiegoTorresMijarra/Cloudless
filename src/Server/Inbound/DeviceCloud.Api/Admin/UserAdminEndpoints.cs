using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Admin;

/// <summary>Body of <c>POST /api/admin/users</c> (identity.md 10.4). <c>Role</c> is <c>user</c>, <c>admin</c> or <c>superadmin</c>.</summary>
public sealed record CreateUserRequest(string? UserName, string? DisplayName, string? Role);

/// <summary>A user in the listing and in the response of its creation; <c>Locked</c> tells whether the lockout is in force now.</summary>
public sealed record UserSummaryResponse(Guid Id, string UserName, string DisplayName, string Role, string Status, bool Locked);

/// <summary>The link of an Invitation: shown once, in the response that issues it.</summary>
public sealed record InvitationLinkResponse(string InvitationUrl, DateTimeOffset ExpiresAt);

/// <summary>Body of <c>PATCH /api/admin/users/{id}</c>.</summary>
public sealed record UpdateProfileRequest(string? DisplayName);

/// <summary>Body of <c>PUT /api/admin/users/{id}/role</c>.</summary>
public sealed record ChangeRoleRequest(string? Role);

/// <summary>Detail of a user (<c>GET /api/admin/users/{id}</c>): lock state and number of active Devices and usable Tokens; never credential data.</summary>
public sealed record UserDetailResponse(Guid Id, string UserName, string DisplayName, string Role, string Status, bool Locked, DateTimeOffset? LockoutEndsAt,
    DateTimeOffset CreatedAt, DateTimeOffset? ActivatedAt, Guid? CreatedByUserId, int ActiveDevices, int ActiveTokens);

/// <summary>The link of a password reset (<c>POST /api/admin/users/{id}/password-reset</c>): shown once.</summary>
public sealed record PasswordResetLinkResponse(string ResetUrl, DateTimeOffset ExpiresAt);

public sealed record CreateUserResponse(UserSummaryResponse User, string InvitationUrl, DateTimeOffset ExpiresAt);

/// <summary>Maps an error code of the use cases to its HTTP status; shared by the endpoints of Identity.</summary>
internal static class ProblemResults
{
    public static IResult From(string? code, string? title = null, IReadOnlyList<string>? reasons = null, Guid? nodeId = null,
        string? reason = null)
    {
        var status = code switch
        {
            IdentityErrorCodes.InsufficientRole or IdentityErrorCodes.NodeActionDenied or IdentityErrorCodes.RoleNotAssignable or IdentityErrorCodes.UserNotManageable or IdentityErrorCodes.DeviceSessionRequired => StatusCodes.Status403Forbidden,
            IdentityErrorCodes.UsernameTaken or IdentityErrorCodes.UserNotPending or IdentityErrorCodes.UserNotActive or IdentityErrorCodes.LastSuperadmin
                or IdentityErrorCodes.CannotChangeOwnRole or IdentityErrorCodes.CannotDeactivateSelf or IdentityErrorCodes.UserNotDeactivated
                or IdentityErrorCodes.ConcurrentUpdate or IdentityErrorCodes.TokenAlreadyRevoked
                or IdentityErrorCodes.DeviceAlreadyRevoked or IdentityErrorCodes.DeviceNotRelinkRequired or IdentityErrorCodes.DeviceNotActive
                or IdentityErrorCodes.ClientIsFirstParty or IdentityErrorCodes.ClientNotConfidential
                or IdentityErrorCodes.ClientDisabled => StatusCodes.Status409Conflict,
            IdentityErrorCodes.UserNotFound or IdentityErrorCodes.InvitationInvalid or IdentityErrorCodes.TokenNotFound or IdentityErrorCodes.DeviceNotFound
                or IdentityErrorCodes.NoticeNotFound or IdentityErrorCodes.ClientNotFound => StatusCodes.Status404NotFound,
            IdentityErrorCodes.SessionRevocationFailed => StatusCodes.Status500InternalServerError,
            _ => StatusCodes.Status400BadRequest,
        };
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (reasons is { Count: > 0 }) extensions["reasons"] = reasons;
        if (nodeId is not null) extensions["nodeId"] = nodeId;
        if (reason is not null) extensions["reason"] = reason;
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
            http.Response.Headers.CacheControl = "no-store"; // carries the Invitation link
            return Results.Created($"/api/admin/users/{user.Id}", new CreateUserResponse(
                new UserSummaryResponse(user.Id, user.UserName, user.DisplayName, user.Role, user.Status, user.Locked),
                result.Invitation!.Url, result.Invitation.ExpiresAt));
        }).RequireAdminOrAbove("user.create");

        routes.MapPost("/api/admin/users/{id:guid}/invitation", async (Guid id, ICurrentPrincipalAccessor accessor, ReissueActivationInvitation useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (result.Succeeded)
                http.Response.Headers.CacheControl = "no-store"; // carries the Invitation link
            return result.Succeeded
                ? Results.Created($"/api/admin/users/{id}", new InvitationLinkResponse(result.Invitation!.Url, result.Invitation.ExpiresAt))
                : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("invitation.reissue");

        routes.MapGet("/api/admin/users", async (string? status, string? role, string? q, ICurrentPrincipalAccessor accessor, ListUsers useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, new ListUsersFilter(role, status, q), http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded
                ? Results.Ok(result.Users!.Select(u => new UserSummaryResponse(u.Id, u.UserName, u.DisplayName, u.Role, u.Status, u.Locked)))
                : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("user.list");

        routes.MapGet("/api/admin/users/{id:guid}", async (Guid id, ICurrentPrincipalAccessor accessor, GetUser useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);
            var u = result.User!;
            return Results.Ok(new UserDetailResponse(u.Id, u.UserName, u.DisplayName, u.Role, u.Status, u.Locked, u.LockoutEndsAt, u.CreatedAt,
                u.ActivatedAt, u.CreatedByUserId, u.ActiveDevices, u.ActiveTokens));
        }).RequireAdminOrAbove("user.get");

        // Open to any interactive user: the use case lets everyone edit their own profile and applies the role rules to the rest.
        routes.MapPatch("/api/admin/users/{id:guid}", async (Guid id, UpdateProfileRequest request, ICurrentPrincipalAccessor accessor, UpdateUserProfile useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, request.DisplayName, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("user.update_profile");

        routes.MapPut("/api/admin/users/{id:guid}/role", async (Guid id, ChangeRoleRequest request, ICurrentPrincipalAccessor accessor, ChangeUserRole useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, request.Role, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireSuperadmin("user.change_role");

        routes.MapPost("/api/admin/users/{id:guid}/password-reset", async (Guid id, ICurrentPrincipalAccessor accessor, IssuePasswordReset useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (result.Succeeded)
                http.Response.Headers.CacheControl = "no-store"; // carries the reset link
            return result.Succeeded
                ? Results.Created($"/api/admin/users/{id}", new PasswordResetLinkResponse(result.Invitation!.Url, result.Invitation.ExpiresAt))
                : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("password.reset");

        routes.MapPost("/api/admin/users/{id:guid}/unlock", async (Guid id, ICurrentPrincipalAccessor accessor, UnlockUser useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("user.unlock");

        routes.MapPost("/api/admin/users/{id:guid}/deactivate", async (Guid id, ICurrentPrincipalAccessor accessor, DeactivateUser useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("user.deactivate");

        routes.MapPost("/api/admin/users/{id:guid}/reactivate", async (Guid id, ICurrentPrincipalAccessor accessor, ReactivateUser useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireAdminOrAbove("user.reactivate");

        return routes;
    }
}
