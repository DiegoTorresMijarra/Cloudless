using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

#pragma warning disable CS9113 // skeleton
public sealed class RequestApproval(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IApprovalsUnitOfWork unitOfWork,
    IApprovalsEventPublisher events,
    IRequesterLabelSource labels,
    IAuditLog audit,
    IApprovalsSettings settings,
    TimeProvider time) : IApprovalsFacade
{
    public Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false) =>
        Task.FromResult<RequestApprovalResult>(new RequestApprovalResult.Rejected("not_implemented"));
}
