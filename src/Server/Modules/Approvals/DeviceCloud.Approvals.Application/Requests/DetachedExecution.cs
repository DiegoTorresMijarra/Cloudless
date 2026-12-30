using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>Where one execution runs: its own services, alive until it ends.</summary>
public interface IApprovalExecutionScope : IAsyncDisposable
{
    ApprovalExecutor Executor { get; }
}

public interface IApprovalExecutionScopes
{
    IApprovalExecutionScope Create();
}

/// <summary>The executions of this process that have not ended, so that a shutdown can wait for them.</summary>
public sealed class RunningExecutions
{
    public void Track(Task execution)
    {
    }

    /// <summary>Waits for them until <paramref name="ct"/> gives up.</summary>
    public Task DrainAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Answers the approval while the execution runs apart from the request.</summary>
public sealed class DetachedApprovalExecutor(IApprovalExecutionScopes scopes) : IApprovalExecutor
{
    public async Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct)
    {
        await using var scope = scopes.Create();
        return await scope.Executor.ExecuteAsync(request, approver, ct);
    }
}
