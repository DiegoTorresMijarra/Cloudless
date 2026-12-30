namespace DeviceCloud.Approvals.Domain;

/// <summary>The codes of approvals.md section 10 that the domain raises itself.</summary>
public static class ApprovalErrorCodes
{
    public const string NotPending = "approval_not_pending";
    public const string Expired = "approval_expired";
    public const string NotFound = "approval_not_found";
    public const string OwnerOnly = "approval_owner_only";
    public const string ParamsMismatch = "approval_params_mismatch";
    public const string Stale = "approval_stale";
    public const string VersionMismatch = "approval_version_mismatch";
    public const string VersionRequired = "approval_version_required";

    /// <summary>Common code of the interactive-only surfaces (approvals.md section 10).</summary>
    public const string InteractiveSessionRequired = "interactive_session_required";

    /// <summary>Cancellation reason and failure code of a request whose credential is no longer valid (section 2.2).</summary>
    public const string RequesterRevoked = "requester_revoked";
    public const string SuperadminRequired = "superadmin_required";
    public const string InvalidQuery = "invalid_query";
    public const string InvalidCursor = "invalid_cursor";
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
