using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

#pragma warning disable CS9113 // Skeleton.
/// <summary>Runs an approved request (approvals.md section 6.2, steps 5 to 9).</summary>
public sealed class ApprovalExecutor(
    ApprovalOperations operations, IApprovalRepository repository, IIdentityQueries identity, IApprovalsSettings settings,
    IAuditLog audit, IAuditContext context, IApprovalsEventPublisher events, IExecutionLog log, ApprovalsInstance instance,
    TimeProvider time) : IApprovalExecutor
{
    public Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct) =>
        Task.FromResult(new ApprovalOutcome(ApprovalStatus.Executing));
}
