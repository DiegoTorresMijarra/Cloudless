using System.Collections.Concurrent;
using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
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
    private readonly ConcurrentDictionary<Task, byte> _running = new();

    public void Track(Task execution)
    {
        _running.TryAdd(execution, 0);
        // Reading the exception keeps a late failure from going unobserved.
        _ = execution.ContinueWith(ended =>
        {
            _ = ended.Exception;
            _running.TryRemove(ended, out _);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Waits for them until <paramref name="ct"/> gives up.</summary>
    public async Task DrainAsync(CancellationToken ct)
    {
        var all = Task.WhenAll(_running.Keys);
        await Task.WhenAny(all, Task.Delay(Timeout.Infinite, ct));
    }
}

/// <summary>
/// Runs the request apart from the call that approved it, with services of its own that live until the operation ends. The
/// call waits for <c>ExecutionTimeout</c> and a margin; after that it answers <c>executing</c> and the execution closes
/// the request whenever it finishes. What it would have shown once is then lost.
/// </summary>
public sealed class DetachedApprovalExecutor(
    IApprovalExecutionScopes scopes, IApprovalsSettings settings, IExecutionLog log, RunningExecutions running, TimeProvider time)
    : IApprovalExecutor
{
    /// <summary>What a cancelled operation has to finish before the caller stops waiting.</summary>
    private static readonly TimeSpan MaxGrace = TimeSpan.FromSeconds(5);

    public async Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown, CancellationToken ct)
    {
        var limit = settings.Current.ExecutionTimeout;
        var work = Task.Run(() => RunAsync(request, approver, shown), CancellationToken.None);
        running.Track(work);

        using var answered = new CancellationTokenSource();
        await Task.WhenAny(work, Task.Delay(limit + (limit < MaxGrace ? limit : MaxGrace), time, answered.Token));
        // A work that ended is always awaited, even if the wait ran out at the same time.
        if (!work.IsCompleted)
        {
            log.Warn(request.Id, request.Operation, "The operation is still running; the response does not wait for it.");
            return new ApprovalOutcome(ApprovalStatus.Executing);
        }

        await answered.CancelAsync();
        return await work;
    }

    private async Task<ApprovalOutcome> RunAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown)
    {
        try
        {
            await using var scope = scopes.Create();
            return await scope.Executor.ExecuteAsync(request, approver, shown, CancellationToken.None);
        }
        catch (Exception e)
        {
            // Nobody may be waiting any more.
            log.Warn(request.Id, request.Operation, "The execution could not be closed.", e.GetType().Name);
            throw;
        }
    }
}
