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
