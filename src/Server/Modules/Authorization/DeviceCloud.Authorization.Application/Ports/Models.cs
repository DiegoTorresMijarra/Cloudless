using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Ports;

/// <summary>A page of a list ordered by a key; <see cref="NextCursor"/> is null on the last page.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>Opaque cursor of the previous page (null for the first) and the page size, already capped by the caller.</summary>
public sealed record PageRequest(string? Cursor, int Limit);

/// <summary>
/// What the evaluator reads of a path (authorization.md 3.1): the Nodes of the path that have the «no inheritance» mark or an ACE of the user or of one of
/// their groups, in the order of the path. A Node of the path without either is not in the slice.
/// </summary>
public sealed record AclSlice(IReadOnlyList<PathNode> Nodes);

/// <summary>A Node whose ACL grants <c>read</c> to the user or to one of their groups (the «shared with me» list).</summary>
public sealed record SharedEntry(Guid NodeId, Guid SpaceId);

public sealed record GroupSummary(Guid Id, string Name, Guid? ManagedByAdminUserId, int MemberCount, DateTimeOffset CreatedAt);

/// <summary>All the groups (<see cref="ManagedByAdminUserId"/> null) or those managed by one admin, paged by group id.</summary>
public sealed record GroupQuery(Guid? ManagedByAdminUserId, PageRequest Page, string? NameContains = null);

public readonly record struct AssignmentTarget(AdminTargetType Type, Guid Id)
{
    public static AssignmentTarget Space(Guid id) => new(AdminTargetType.Space, id);
    public static AssignmentTarget User(Guid id) => new(AdminTargetType.User, id);
}

/// <summary>What one admin manages: Spaces and users (the Spaces of a managed user are resolved by the caller, Q53).</summary>
public sealed record AdminScope(IReadOnlyList<Guid> SpaceIds, IReadOnlyList<Guid> UserIds)
{
    public static AdminScope Empty { get; } = new([], []);
}

/// <summary>A stored assignment of one admin, as the listing shows it.</summary>
public sealed record StoredAssignment(AdminTargetType TargetType, Guid TargetId, DateTimeOffset AssignedAt, AdminAssignmentOrigin Origin);

/// <summary>One stored assignment as the reconciliation reads it (issue 0091).</summary>
public sealed record AssignmentRow(Guid AdminUserId, AdminTargetType TargetType, Guid TargetId);

/// <summary>An admin assigned to one target, with the origin of the assignment.</summary>
public sealed record TargetAdminRow(Guid AdminUserId, AdminAssignmentOrigin Origin);

/// <summary>Another transaction changed the row since it was read (optimistic concurrency of <c>UserGroup.RowVersion</c>).</summary>
public sealed class AuthorizationConcurrencyException(string message, Exception? inner = null) : Exception(message, inner);
