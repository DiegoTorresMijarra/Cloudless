namespace DeviceCloud.Approvals.Domain;

/// <summary>
/// One change of state produced by <see cref="ApprovalRequest"/>: the state it starts from and the values it writes.
/// A null value leaves the stored one as it is. The repository applies it as a single conditional update.
/// </summary>
public sealed record ApprovalTransition(ApprovalStatus From, ApprovalStatus To, DateTimeOffset At)
{
    public DateTimeOffset? DecidedAt { get; init; }
    public Guid? DecidedByUserId { get; init; }
    public Guid? DecidedSessionId { get; init; }
    public DateTimeOffset? ExecutingSince { get; init; }
    public Guid? ExecutingInstanceId { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public string? ResultJson { get; init; }
    public string? FailureCode { get; init; }
    public bool DecidedBySuperadmin { get; init; }
    public bool Reauthenticated { get; init; }
}
