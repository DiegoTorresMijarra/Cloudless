namespace DeviceCloud.Authorization.Contracts;

/// <summary>Marker of the events Authorization publishes in process (authorization.md 7).</summary>
public interface IAuthorizationEvent;

/// <summary>
/// Handler of an Authorization event, written by the module that consumes it. Handlers must be idempotent; a failing handler is logged
/// and never affects the use case or the other handlers.
/// </summary>
public interface IAuthorizationEventHandler<in TEvent> where TEvent : IAuthorizationEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>An admin assignment was created or removed. <c>TargetType</c> is <c>space</c> or <c>user</c>; <c>Origin</c> is <c>manual</c>, <c>created_by_admin</c>, <c>role_changed</c> or <c>space_deleted</c>.</summary>
public sealed record AdminAssignmentChanged(Guid AdminUserId, string TargetType, Guid TargetId, bool Assigned, string Origin) : IAuthorizationEvent;

/// <summary>A user joined (<c>Added</c>) or left a group. Consumers must treat it as «the user's access may have changed».</summary>
public sealed record GroupMembershipChanged(Guid GroupId, Guid UserId, bool Added) : IAuthorizationEvent;

/// <summary>A group was deleted together with its members and its ACEs.</summary>
public sealed record GroupDeleted(Guid GroupId) : IAuthorizationEvent;

/// <summary>An ACE was set (<c>Removed</c> false) or removed on a Node. <c>PrincipalType</c> is <c>user</c> or <c>group</c>.</summary>
public sealed record AceChanged(Guid NodeId, Guid SpaceId, string PrincipalType, Guid PrincipalId, bool Removed) : IAuthorizationEvent;

/// <summary>The «no inheritance» mark of a folder was set (<see cref="InheritanceCut"/> true) or removed (issue 0085).</summary>
public sealed record InheritanceChanged(Guid NodeId, Guid SpaceId, bool InheritanceCut) : IAuthorizationEvent;
