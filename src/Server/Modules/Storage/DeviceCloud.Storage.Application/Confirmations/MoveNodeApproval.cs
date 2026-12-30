using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary>How many candidates the calculation of new readers evaluates (<c>Mcp:SharingDelta:MaxPrincipals</c>, mcp.md 5.6).</summary>
public sealed record SharingDeltaSettings(int MaxPrincipals = 200)
{
    public const int MinPrincipals = 10;
    public const int MaxAllowedPrincipals = 5000;
}

#pragma warning disable CS9113 // skeleton
public sealed class MoveNodeApproval(DescribeApprovalTargets describe, NodeMoves moves, INodeRepository nodes, IIngestionReads reads,
    IAuthorizationQueries queries, SharingDeltaSettings sharing) : IApprovalOperation
{
    public string Operation => "storage.move_node";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected(ApprovalTexts.InvalidRequest));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(ApprovalTexts.Gone());

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(JsonSerializer.SerializeToElement(Array.Empty<object>()));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed(ApprovalTexts.InvalidRequest));
}
