using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <summary>Error codes of the assignment use cases (authorization.md 10.3). The HTTP adapter maps each one.</summary>
public static class AssignmentErrors
{
    public const string InsufficientRole = "insufficient_role";
    /// <summary>Defence in depth (authorization.md 6): only a user in an interactive (Pwa) Session may run this use case.</summary>
    public const string InteractiveSessionRequired = "interactive_session_required";
    public const string SuperadminRequired = "superadmin_required";
    public const string UserNotFound = "user_not_found";
    public const string SpaceNotFound = "space_not_found";
    public const string NotAnAdmin = "not_an_admin";
    public const string TargetNotAssignable = "target_not_assignable";
    public const string SpaceDeleting = "space_deleting";
    public const string AssignmentNotFound = "assignment_not_found";
    public const string SpaceReachableViaUser = "space_reachable_via_user";
    public const string InvalidQuery = "invalid_query";
}

/// <summary>Outcome of a use case: a value or an error code (with <see cref="ViaUserId"/> for <c>space_reachable_via_user</c>).</summary>
public sealed record AssignmentResult<T>(T? Value, string? Error, Guid? ViaUserId = null)
{
    public bool Succeeded => Error is null;
    public static AssignmentResult<T> Ok(T value) => new(value, null);
    public static AssignmentResult<T> Fail(string error, Guid? viaUserId = null) => new(default, error, viaUserId);
}

public static class AssignmentOrigins
{
    public const string Manual = "manual";
    public const string CreatedByAdmin = "created_by_admin";
    public const string OwnerAssigned = "owner_assigned";
    public const string SpaceDeleted = "space_deleted";
    public const string RoleChanged = "role_changed";
    public const string Reconciled = "reconciled";
}

/// <param name="AssignedAt">Null for <c>owner_assigned</c> (nothing is stored). ViaUserId only for <c>owner_assigned</c>.</param>
public sealed record AssignedSpaceView(Guid SpaceId, string Name, string Origin, DateTimeOffset? AssignedAt, Guid? ViaUserId);

public sealed record AssignedUserView(Guid UserId, string UserName, string Origin, DateTimeOffset AssignedAt);

public sealed record AdminAssignmentsView(IReadOnlyList<AssignedSpaceView> Spaces, IReadOnlyList<AssignedUserView> Users);

public sealed record AdminOfView(Guid AdminUserId, string UserName, string Origin);
