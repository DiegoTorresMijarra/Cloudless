#pragma warning disable CS9113 // skeleton
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Confirmations;

public abstract class StorageApprovalOperation : IApprovalOperation
{
    public abstract string Operation { get; }
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;
    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));
    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { }), ""));
    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(new { }));
    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}

public sealed class TrashNodeApproval(DescribeApprovalTargets describe, NodeTrash trash) : StorageApprovalOperation
{
    public override string Operation => "storage.trash_node";
}

public sealed class DeleteVersionApproval(DescribeApprovalTargets describe, VersionManagement versions) : StorageApprovalOperation
{
    public override string Operation => "storage.delete_version";
}

public sealed class PurgeTrashedNodeApproval(DescribeApprovalTargets describe, PurgeTrash purge) : StorageApprovalOperation
{
    public override string Operation => "storage.purge_trashed_node";
}

public sealed class DescribeApprovalTargets(INodeRepository nodes, ISpaceRepository spaces, IFileVersionRepository versions, IIngestionReads reads, NodeAccessGuard guard)
{
}
