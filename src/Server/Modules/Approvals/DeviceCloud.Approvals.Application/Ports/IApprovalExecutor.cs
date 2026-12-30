using System.Text.Json;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>What the execution of an approved request left, as the response of <c>approve</c> shows it (approvals.md section 10).</summary>
public sealed record ApprovalOutcome(ApprovalStatus Status, JsonElement? Result = null, string? FailureCode = null, JsonElement? ShownOnce = null)
{
    /// <summary>The status as the API spells it.</summary>
    public string StatusName => Status.ToString().ToLowerInvariant();
}

/// <summary>
/// Runs a request that the decision has just moved to <c>Executing</c> with the principal of its approver (approvals.md section
/// 6.2, steps 6 to 8; issue 0300). The caller going away does not cancel it. Without an implementation nothing is approved.
/// </summary>
public interface IApprovalExecutor
{
    Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct);
}
