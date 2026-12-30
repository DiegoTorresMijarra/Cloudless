using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>What the inbound adapters of the AI see of Approvals: each call goes to its use case.</summary>
public sealed class ApprovalsFacade(RequestApproval request, Confirmations confirmations) : IApprovalsFacade
{
    public Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false) =>
        request.RequestAsync(requester, operation, parameters, mcpCallId, ct, deliverAsTask);

    public Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct) =>
        confirmations.IssueAsync(requester, tool, paramsHash, ct);

    public Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
        string token, CancellationToken ct) => confirmations.RedeemAsync(requester, tool, paramsHash, token, ct);
}
