namespace DeviceCloud.Approvals.Contracts;

/// <summary>An event of the Approvals module (approvals.md section 9.1), published after the commit and without outbox (Q36).</summary>
public interface IApprovalsEvent;

public sealed record ApprovalRequested(Guid ApprovalId, Guid OwnerUserId, string Operation, DateTimeOffset ExpiresAt) : IApprovalsEvent;

/// <summary><see cref="Status"/> is the name of the state the request ended in.</summary>
public sealed record ApprovalDecided(Guid ApprovalId, Guid OwnerUserId, string Status, bool DecidedBySuperadmin) : IApprovalsEvent;

public sealed record ApprovalExpired(Guid ApprovalId, Guid OwnerUserId) : IApprovalsEvent;

/// <summary>A handler of an Approvals event. It must be idempotent; its failure does not affect the use case that published.</summary>
public interface IApprovalsEventHandler<in TEvent>
    where TEvent : IApprovalsEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
