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

/// <summary>A Space was created (storage.md 7.1). <c>Kind</c> is <c>personal</c> or <c>shared</c> (Contracts do not see the Domain enum). <c>CreatedByUserId</c> is who created a shared Space; null for a personal one (created by the system, issue 0081).</summary>
public sealed record SpaceCreated(Guid SpaceId, Guid RootNodeId, Guid OwnerUserId, string Kind, Guid? CreatedByUserId = null) : IStorageEvent;

/// <summary>A Node was created in a Space (storage.md 7.1). In 0052 only folders are created, so <c>Kind</c> is <c>folder</c>; 0054 adds <c>deviceroot</c> and 0055 publishes <c>file</c> when a commit creates the File (Contracts do not see the Domain enum).</summary>
public sealed record NodeCreated(Guid NodeId, Guid SpaceId, Guid ParentId, string Kind) : IStorageEvent;

/// <summary>The <c>DeviceRoot</c> of a Device was created in a Space (storage.md 6.3, 7.1). Not published when it already existed.</summary>
public sealed record DeviceRootCreated(Guid NodeId, Guid DeviceId, Guid SpaceId) : IStorageEvent;

/// <summary>The owner of a shared Space changed (storage.md 7.1).</summary>
public sealed record SpaceOwnerChanged(Guid SpaceId, Guid OldOwnerUserId, Guid NewOwnerUserId) : IStorageEvent;

/// <summary>A Space and everything in it is gone (storage.md 6.12, 7.1). Published once, after the last batch of the deletion has committed.</summary>
public sealed record SpaceDeleted(Guid SpaceId) : IStorageEvent;

/// <summary>A Version was created (storage.md 7.1). <c>IsCurrent</c> is false for an older Version kept in the history.</summary>
public sealed record FileVersionCreated(Guid VersionId, Guid NodeId, Guid SpaceId, string BlobHash, long Size, bool IsCurrent, Guid UploadedByUserId) : IStorageEvent;

/// <summary>Why a Version was removed (storage.md 7.1).</summary>
public enum FilePurgeReason
{
    Retention,
    Manual,
    Trash,

    /// <summary>Versioning is off and a newer Version took its place.</summary>
    Replaced,
    SpaceDeleted,
}

/// <summary>A Version was removed (storage.md 7.1). <c>AncestorIds</c> go from the parent of the File up to the root of the Space.</summary>
public sealed record FileVersionPurged(
    Guid VersionId, Guid NodeId, Guid SpaceId, string BlobHash, FilePurgeReason Reason, IReadOnlyList<Guid> AncestorIds, string Name, bool WasCurrent) : IStorageEvent;

/// <summary>A Node got another parent inside its Space (storage.md 7.1). Published also when the same request renames it (then <see cref="NodeRenamed"/> too).</summary>
public sealed record NodeMoved(Guid NodeId, Guid OldParentId, Guid NewParentId) : IStorageEvent
{
    /// <summary>The Space before and after the move; they differ only in a move between Spaces (storage.md 12.1).</summary>
    public Guid OldSpaceId { get; init; }
    public Guid NewSpaceId { get; init; }
}

/// <summary>A Node got another name (storage.md 7.1).</summary>
public sealed record NodeRenamed(Guid NodeId, string OldName, string NewName) : IStorageEvent;

/// <summary>
/// A usage counter reached a threshold of its quota (storage.md 2.6, 7.1). <c>ScopeType</c> is <c>space</c> or <c>user</c> (Contracts do not see the Domain
/// enum), <c>Percent</c> is 80 or 100. Published once per crossing: after the commit that crossed it, or after the rejection that stored the 100 %.
/// </summary>
public sealed record QuotaThresholdReached(string ScopeType, Guid ScopeId, int Percent, long UsedBytes, long QuotaBytes) : IStorageEvent;

/// <summary>A Node and its active descendants were sent to the trash (storage.md 6.7, 7.1). <c>NodeCount</c> includes the trash root.</summary>
public sealed record NodeTrashed(Guid TrashRootId, Guid SpaceId, int NodeCount) : IStorageEvent;

/// <summary>
/// Nodes were deleted for good by the purge of a trash root (storage.md 6.7, 7.1). One event per committed batch, so it carries at most one batch of
/// Nodes (leaves first); their Versions were announced with <see cref="FileVersionPurged"/> (reason <see cref="FilePurgeReason.Trash"/>).
/// </summary>
public sealed record NodePurged(Guid SpaceId, IReadOnlyList<Guid> NodeIds) : IStorageEvent;

/// <summary>A trash root and the Nodes that went with it came back (storage.md 6.7, 7.1). <c>NodeCount</c> includes the trash root.</summary>
public sealed record NodeRestored(Guid TrashRootId, Guid SpaceId, int NodeCount) : IStorageEvent;
