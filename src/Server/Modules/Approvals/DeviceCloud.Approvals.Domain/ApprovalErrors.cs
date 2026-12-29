namespace DeviceCloud.Approvals.Domain;

/// <summary>The codes of approvals.md section 10 that the domain raises itself.</summary>
public static class ApprovalErrorCodes
{
    public const string NotPending = "approval_not_pending";
    public const string Expired = "approval_expired";

    /// <summary>Cancellation reason and failure code of a request whose credential is no longer valid (section 2.2).</summary>
    public const string RequesterRevoked = "requester_revoked";
}

/// <summary>A decision on a request that is not <c>Pending</c>. The request does not change.</summary>
public sealed class ApprovalNotPendingException() : Exception(ApprovalErrorCodes.NotPending)
{
    public string Code => ApprovalErrorCodes.NotPending;
}

/// <summary>
/// A decision on an expired request. When this decision is the one that found it expired, the request has moved to
/// <c>Expired</c> and <see cref="Transition"/> is the change the caller has to persist.
/// </summary>
public sealed class ApprovalExpiredException(ApprovalTransition? transition = null) : Exception(ApprovalErrorCodes.Expired)
{
    public string Code => ApprovalErrorCodes.Expired;

    public ApprovalTransition? Transition { get; } = transition;
}
