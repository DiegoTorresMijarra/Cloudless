using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>What the inbound adapters of the AI see of Approvals: each call goes to its use case.</summary>
public sealed class ApprovalsFacade(RequestApproval request, Confirmations confirmations, GetApprovalForRequester read,
    CancelApproval cancel) : IApprovalsFacade
{
    public async Task<RequesterApproval?> GetForRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct) =>
        (await read.ExecuteAsync(requester, approvalId, ct)).Value;

    public async Task<CancelResult> CancelByRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct) =>
        await cancel.ExecuteAsync(requester, approvalId, ct) switch
        {
            null => CancelResult.Cancelled,
            ApprovalErrorCodes.NotPending => CancelResult.NotPending,
            _ => CancelResult.NotFound,
        };

    public Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false,
        Func<CancellationToken, Task>? beforePrepare = null) =>
        request.RequestAsync(requester, operation, parameters, mcpCallId, ct, deliverAsTask, beforePrepare);

    public Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct) =>
        confirmations.IssueAsync(requester, tool, paramsHash, ct);

    public Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
        string token, CancellationToken ct) => confirmations.RedeemAsync(requester, tool, paramsHash, token, ct);
}
