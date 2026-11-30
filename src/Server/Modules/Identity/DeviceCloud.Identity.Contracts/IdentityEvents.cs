namespace DeviceCloud.Identity.Contracts;

/// <summary>A domain event of the Identity module, published in process after the commit (identity.md 7.1, Q36).</summary>
public interface IIdentityEvent;

/// <summary>Handler of an Identity event. Handlers must be idempotent; a failing handler is logged and never affects the use case.</summary>
public interface IIdentityEventHandler<in TEvent> where TEvent : IIdentityEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>The global role of a user changed (issue 0026).</summary>
public sealed record UserRoleChanged(Guid UserId, GlobalRole OldRole, GlobalRole NewRole, Guid ChangedBy) : IIdentityEvent;
