namespace DeviceCloud.Storage.Contracts;

/// <summary>A domain event of the Storage module, published in process after the commit (storage.md 7.1, Q36).</summary>
public interface IStorageEvent;

/// <summary>
/// Handler of a Storage event, written by the module that consumes it (it references only this Contracts project). Handlers must be
/// idempotent; a failing handler is logged and never affects the use case or the other handlers.
/// </summary>
public interface IStorageEventHandler<in TEvent> where TEvent : IStorageEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>
/// Publishes a Storage event to every registered <see cref="IStorageEventHandler{TEvent}"/> once the use case has committed. There is
/// no outbox (Q36): a consumer that missed an event repairs itself with its reconciliation.
/// </summary>
public interface IStorageEventPublisher
{
    Task PublishAsync(IStorageEvent @event, CancellationToken ct);
}

/// <summary>A Space was created (storage.md 7.1). <c>Kind</c> is <c>personal</c> or <c>shared</c> (Contracts do not see the Domain enum).</summary>
public sealed record SpaceCreated(Guid SpaceId, Guid RootNodeId, Guid OwnerUserId, string Kind) : IStorageEvent;

/// <summary>A Node was created in a Space (storage.md 7.1). In 0052 only folders are created, so <c>Kind</c> is <c>folder</c>; 0054 adds <c>deviceroot</c> and 0055 decides for files (Contracts do not see the Domain enum).</summary>
public sealed record NodeCreated(Guid NodeId, Guid SpaceId, Guid ParentId, string Kind) : IStorageEvent;

/// <summary>The <c>DeviceRoot</c> of a Device was created in a Space (storage.md 6.3, 7.1). Not published when it already existed.</summary>
public sealed record DeviceRootCreated(Guid NodeId, Guid DeviceId, Guid SpaceId) : IStorageEvent;

/// <summary>The owner of a shared Space changed (storage.md 7.1).</summary>
public sealed record SpaceOwnerChanged(Guid SpaceId, Guid OldOwnerUserId, Guid NewOwnerUserId) : IStorageEvent;

/// <summary>A Node got another parent inside its Space (storage.md 7.1). Published also when the same request renames it (then <see cref="NodeRenamed"/> too).</summary>
public sealed record NodeMoved(Guid NodeId, Guid OldParentId, Guid NewParentId) : IStorageEvent;

/// <summary>A Node got another name (storage.md 7.1).</summary>
public sealed record NodeRenamed(Guid NodeId, string OldName, string NewName) : IStorageEvent;
