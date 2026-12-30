#pragma warning disable CS9113 // skeleton
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary><c>storage.write_inline_file</c>: <see cref="WriteInlineFile"/> with the content already stored (storage.md 14.1, N9).</summary>
public sealed class WriteInlineFileApproval(StorageIngestion ingestion, DescribeApprovalTargets describe, IBlobStore blobStore) : IApprovalOperation
{
    /// <summary>The limit of mcp.md 6.3 (N9). Approvals does not enforce it yet.</summary>
    public const int MaxPendingPerCredential = 2;
    public const string TooManyPendingCode = "write_too_many_pending";

    public string Operation => "storage.write_inline_file";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected(""));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(new { }));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed(""));
}

/// <summary><c>storage.restore_version</c>: <see cref="VersionManagement.RestoreAsync"/> after its preview.</summary>
public sealed class RestoreVersionApproval(StorageIngestion ingestion, DescribeApprovalTargets describe, VersionManagement versions) : IApprovalOperation
{
    public string Operation => "storage.restore_version";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected(""));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(new { }));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed(""));
}
