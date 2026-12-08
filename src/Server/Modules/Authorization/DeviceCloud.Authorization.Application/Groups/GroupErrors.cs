using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Groups;

/// <summary>Error codes of the group use cases (authorization.md 10.2). The HTTP adapter maps each one.</summary>
public static class GroupErrors
{
    public const string GroupNameTaken = AuthorizationErrorCodes.GroupNameTaken;
    public const string InvalidCursor = "invalid_cursor";
    public const string GroupNotFound = "group_not_found";
    public const string GroupNotManageable = "group_not_manageable";
    public const string UserNotManageable = "user_not_manageable";
    public const string UserNotActive = "user_not_active";
    public const string CannotAddSelf = "cannot_add_self";
    public const string CannotRemoveSelf = "cannot_remove_self";
    public const string ConfirmationRequired = "confirmation_required";
}

/// <summary>Outcome of a group use case: a value or an error code (with <see cref="AceCount"/> for <c>confirmation_required</c>).</summary>
public sealed record GroupResult<T>(T? Value, string? Error, int? AceCount = null)
{
    public bool Succeeded => Error is null;
    public static GroupResult<T> Ok(T value) => new(value, null);
    public static GroupResult<T> Fail(string error, int? aceCount = null) => new(default, error, aceCount);
}

public sealed record GroupCreatedView(Guid Id, string Name, Guid? ManagedByAdminUserId);

public sealed record GroupMemberView(Guid UserId, string UserName, string DisplayName);

public sealed record GroupDetailView(Guid Id, string Name, Guid? ManagedByAdminUserId, IReadOnlyList<GroupMemberView> Members);
