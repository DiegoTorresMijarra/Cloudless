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
