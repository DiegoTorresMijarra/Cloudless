using System.Text.Json;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>What the inbound adapters of the AI use (approvals.md section 3.3). It grows with the issues that need it.</summary>
public interface IApprovalsFacade
{
    Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false);
}

/// <summary><see cref="SimilarInterruptedId"/>: an equal request interrupted in the last 24 hours, whose outcome is unknown.</summary>
public sealed record ApprovalSummary(Guid Id, string Operation, string Status, string Summary, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, Guid? SimilarInterruptedId = null);

public abstract record RequestApprovalResult
{
    public sealed record Created(ApprovalSummary Approval) : RequestApprovalResult;

    public sealed record Existing(ApprovalSummary Approval) : RequestApprovalResult;

    public sealed record Rejected(string Code) : RequestApprovalResult;

    /// <summary>The code of this result is <see cref="ApprovalRequestErrorCodes.TooManyPending"/>.</summary>
    public sealed record TooMany(TimeSpan RetryAfter) : RequestApprovalResult;
}

public static class ApprovalRequestErrorCodes
{
    public const string UnknownOperation = "unknown_operation";
    public const string TooManyPending = "too_many_pending_approvals";
    public const string InteractiveSessionNotAllowed = "interactive_session_not_allowed";
    public const string SessionKindNotAllowed = "session_kind_not_allowed";
    public const string TokenKindNotAllowed = "token_kind_not_allowed";
    public const string InvalidRequest = "invalid_request";
}
