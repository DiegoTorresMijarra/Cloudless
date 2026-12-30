#pragma warning disable CS9113 // skeleton of the red commit
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>The id of this process, written on the requests it executes (approvals.md section 6.2).</summary>
public sealed record ApprovalsInstance(Guid Id);

/// <summary>
/// The answer of <see cref="ApproveRequest"/>: an error <see cref="Code"/> (with the new <see cref="View"/> for
/// <c>approval_stale</c>), <see cref="Unavailable"/> when this server cannot execute it, or the <see cref="Outcome"/>.
/// </summary>
public sealed record ApproveResult(string? Code = null, ApprovalView? View = null, ApprovalOutcome? Outcome = null, bool Unavailable = false);

/// <summary>The owner approves a request in a Pwa Session (approvals.md section 6.2, steps 1 to 5).</summary>
public sealed class ApproveRequest(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IEnumerable<IApprovalExecutor> executors,
    IApprovalsEventPublisher events,
    IAuditLog audit,
    ApprovalsInstance instance,
    TimeProvider time)
{
    public Task<ApproveResult> ExecuteAsync(CurrentPrincipal approver, Guid id, int? version, string? paramsHash, string? viewHash,
        string? sourceAddress, CancellationToken ct) => Task.FromResult(new ApproveResult());
}

/// <summary>The owner rejects a request in a Pwa Session. Nothing is executed.</summary>
public sealed class RejectRequest(
    IApprovalRepository repository,
    IApprovalsEventPublisher events,
    IAuditLog audit,
    TimeProvider time)
{
    /// <summary>Null when the request has been rejected, else the error code.</summary>
    public Task<string?> ExecuteAsync(CurrentPrincipal approver, Guid id, int? version, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}
