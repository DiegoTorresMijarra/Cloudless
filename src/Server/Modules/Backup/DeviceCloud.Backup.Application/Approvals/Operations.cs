using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Approvals;

#pragma warning disable CS9113 // skeleton

public sealed class CreateJobApproval(JobSupport support, CreateJob create) : IApprovalOperation
{
    public string Operation => "backup.create_job";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { targets = Array.Empty<object>(), details = Array.Empty<object>(), warnings = Array.Empty<string>() }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(""));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}

public sealed class UpdateJobApproval(JobSupport support, IBackupJobRepository jobs, UpdateJob update) : IApprovalOperation
{
    public string Operation => "backup.update_job";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { targets = Array.Empty<object>(), details = Array.Empty<object>(), warnings = Array.Empty<string>() }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(""));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}

public sealed class DeleteJobApproval(JobSupport support, IBackupJobRepository jobs, ManageJob manage) : IApprovalOperation
{
    public string Operation => "backup.delete_job";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { targets = Array.Empty<object>(), details = Array.Empty<object>(), warnings = Array.Empty<string>() }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(""));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}

public sealed class CancelRunApproval(JobSupport support, IBackupRunRepository runs, CancelRun cancel) : IApprovalOperation
{
    public string Operation => "backup.cancel_run";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Rejected("not_implemented"));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult(new ApprovalView(JsonSerializer.SerializeToElement(new { targets = Array.Empty<object>(), details = Array.Empty<object>(), warnings = Array.Empty<string>() }), ""));

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(""));

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("not_implemented"));
}

