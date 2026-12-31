using System.Text.Json;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Contracts;

/// <summary><c>TwoLayer</c> operations also need a confirmation before the request (ADR-0012).</summary>
public enum ApprovalOperationKind
{
    TwoLayer,
    ApprovalOnly,
}

/// <summary>
/// A sensitive action that an AI may only ask for (approvals.md section 3.2). The module that owns the action registers one
/// implementation per <see cref="Operation"/> in DI; two with the same name stop the Host from starting.
/// </summary>
public interface IApprovalOperation
{
    string Operation { get; }

    ApprovalOperationKind Kind { get; }

    bool RequiresReauthentication => false;

    /// <summary>How many requests of this operation a credential may have pending; null, only the general limits.</summary>
    int? MaxPendingPerCredential => null;

    /// <summary>The code of the request over <see cref="MaxPendingPerCredential"/>.</summary>
    string? TooManyPendingCode => null;

    /// <summary>
    /// How many requests of this operation may have ended without running (cancelled, rejected or expired) among those a credential made
    /// in the window, before the next is refused with <see cref="TooManyPendingCode"/>; null, no limit.
    /// </summary>
    (int Max, TimeSpan Window)? UnsuccessfulLimit => null;

    /// <summary>
    /// Fields of the result, or of the details of a failure, that the requester must not receive; the owner keeps them.
    /// Asked right before executing, while the targets are still there to be looked at.
    /// </summary>
    Task<IReadOnlyList<string>> WithheldFromRequesterAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Its <c>approval_target_changed</c> is hidden from the requester, as <c>HiddenFromRequester</c> says.</summary>
    bool HidesTargetChange => false;

    /// <summary>Validates the request with the AI principal and describes its targets.</summary>
    Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct);

    /// <summary>What the approver is shown, computed now.</summary>
    Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct);

    Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct);

    /// <summary>
    /// Runs the approved operation. <paramref name="ct"/> is cancelled after <c>ExecutionTimeout</c>, and it only serves until
    /// the commit: from it on, everything uses <see cref="CancellationToken.None"/>. A cancellation may only be propagated when
    /// nothing has been saved, because the request then ends as <c>Failed(timeout)</c>, which says that nothing was done.
    /// The services of the operation live in a scope of the execution, not of the HTTP request.
    /// </summary>
    Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct);

    /// <summary>
    /// <see cref="ExecuteAsync"/> knowing what the approver was shown (<see cref="ApprovalView.Shown"/> of the view whose hash was
    /// approved): for an operation whose consequences may grow without the fingerprint changing, while shrinking is accepted.
    /// </summary>
    Task<ApprovalExecution> ExecuteShownAsync(CurrentPrincipal approver, JsonElement parameters, JsonElement? shown, CancellationToken ct) =>
        ExecuteAsync(approver, parameters, ct);
}

/// <summary>
/// A <see cref="ApprovalOperationKind.TwoLayer"/> operation that an adapter can also run after asking the person in the client
/// (mcp.md 5): the question and the summary of the request are written by the same code.
/// </summary>
public interface IConfirmableOperation : IApprovalOperation
{
    /// <summary>The refusals of <see cref="IApprovalOperation.PrepareAsync"/>, and what to ask.</summary>
    Task<ConfirmationPreview> PreviewAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct);
}

public abstract record ConfirmationPreview
{
    /// <summary><see cref="Shown"/> is what the confirmation is bound to: if it changes, the question has to be asked again.</summary>
    public sealed record Ok(string Question, JsonElement Shown) : ConfirmationPreview;

    public sealed record Rejected(string Code) : ConfirmationPreview;
}

public abstract record ApprovalPreparation
{
    public sealed record Ok(IReadOnlyList<Guid> TargetNodeIds, JsonElement Targets, string Summary, AiText? AiText = null)
        : ApprovalPreparation;

    public sealed record Rejected(string Code) : ApprovalPreparation
    {
        /// <summary>
        /// The rejection says that the target is no longer the one of the request. Asking answers <see cref="Code"/>; approving ends in
        /// <c>approval_target_changed</c>, hidden or not from the requester as <see cref="IApprovalOperation.HidesTargetChange"/> says.
        /// </summary>
        public bool TargetChanged { get; init; }

        /// <summary>What the requester may be told besides the code; never a value it did not write.</summary>
        public IReadOnlyDictionary<string, string>? Details { get; init; }
    }
}

/// <summary><see cref="ViewHash"/> is the SHA-256 (lowercase hex) of what is shown to the approver.</summary>
/// <summary><see cref="Shown"/> never leaves the server: it goes back to <see cref="IApprovalOperation.ExecuteShownAsync"/>.</summary>
public sealed record ApprovalView(JsonElement Content, string ViewHash, JsonElement? Shown = null);

public abstract record ApprovalExecution
{
    public IReadOnlyList<string> WithheldFromRequester { get; init; } = [];

    /// <summary>A result or the details of a failure without the fields its requester must not receive.</summary>
    public static JsonElement Without(JsonElement json, IReadOnlyCollection<string> fields) =>
        fields.Count == 0 || json.ValueKind != JsonValueKind.Object
            ? json
            : JsonSerializer.SerializeToElement(json.EnumerateObject().Where(p => !fields.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value));

    /// <summary><see cref="ShownOnce"/> goes only to the approver: it is never stored, audited or logged.</summary>
    public sealed record Succeeded(JsonElement Public, JsonElement? ShownOnce = null) : ApprovalExecution;

    public sealed record Failed(string Code, JsonElement? Details = null) : ApprovalExecution
    {
        /// <summary>
        /// The code tells the AI something it may not learn, such as whether a user exists: the public result is
        /// <c>execution_failed</c> and the code is only for the approver.
        /// </summary>
        public bool HiddenFromRequester { get; init; } = Code is "principal_not_found" or "user_not_found";
    }
}
