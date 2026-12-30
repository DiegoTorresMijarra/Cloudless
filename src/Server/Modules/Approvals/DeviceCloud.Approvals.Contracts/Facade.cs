using System.Text.Json;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>What the inbound adapters of the AI use (approvals.md section 3.3). It grows with the issues that need it.</summary>
public interface IApprovalsFacade
{
    Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false);

    /// <summary>The signed, single use token of a confirmation; only an AI credential asks for one.</summary>
    Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct);

    Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
        string token, CancellationToken ct);
}

public abstract record ConfirmationRedemption
{
    public sealed record Valid : ConfirmationRedemption;

    /// <summary><see cref="Reason"/> is one of <see cref="ConfirmationRejectionReasons"/>.</summary>
    public sealed record Invalid(string Reason) : ConfirmationRedemption;
}

public static class ConfirmationRejectionReasons
{
    public const string BadSignature = "bad_signature";
    public const string Expired = "expired";
    public const string OtherCredential = "other_credential";
    public const string OtherTool = "other_tool";
    public const string ParamsChanged = "params_changed";
    public const string Replayed = "replayed";
}

/// <summary><see cref="SimilarInterruptedId"/>: an equal request interrupted in the last 24 hours, whose outcome is unknown.</summary>
public sealed record ApprovalSummary(Guid Id, string Operation, string Status, string Summary, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, Guid? SimilarInterruptedId = null);

public abstract record RequestApprovalResult
{
    public sealed record Created(ApprovalSummary Approval) : RequestApprovalResult;

    public sealed record Existing(ApprovalSummary Approval) : RequestApprovalResult;

    public sealed record Rejected(string Code) : RequestApprovalResult
    {
        /// <summary>Those of <see cref="ApprovalPreparation.Rejected.Details"/>, when the operation is the one that refuses.</summary>
        public IReadOnlyDictionary<string, string>? Details { get; init; }
    }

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
