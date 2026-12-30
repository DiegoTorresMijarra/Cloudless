using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>
/// Runs an approved request (approvals.md section 6.2, steps 5 to 9). Nothing of the caller cancels it: only
/// <c>ExecutionTimeout</c> cuts the run.
/// </summary>
public sealed class ApprovalExecutor(
    ApprovalOperations operations, IApprovalRepository repository, IIdentityQueries identity, IApprovalsSettings settings,
    IAuditLog audit, IAuditContext context, IApprovalsEventPublisher events, IExecutionLog log, ApprovalsInstance instance,
    TimeProvider time) : IApprovalExecutor
{
    private const string ExecutionFailed = "execution_failed";
    private const string TimedOut = "timeout";
    private const string TargetChanged = "approval_target_changed";
    private const int SaveAttempts = 3;

    /// <summary>What a cancelled operation has to finish before the request is given up on.</summary>
    private static readonly TimeSpan MaxGrace = TimeSpan.FromSeconds(5);

    /// <summary>Failures that would tell the AI who exists: the approver sees them, the stored result does not.</summary>
    private static readonly string[] DirectoryFailures = ["principal_not_found", "user_not_found"];

    public async Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct)
    {
        context.Set(AuditContextKeys.ApprovalId, request.Id.ToString());
        context.Set(AuditContextKeys.ApprovalOperation, request.Operation);
        context.Set(AuditContextKeys.RequesterKind, request.RequesterKind.ToString());
        context.Set(AuditContextKeys.RequesterId, request.RequesterCredentialId.ToString());
        try
        {
            return await RunAsync(request, approver) is { } execution
                ? await CloseAsync(request, approver, execution)
                : new ApprovalOutcome(ApprovalStatus.Executing);
        }
        finally
        {
            context.Remove(AuditContextKeys.ApprovalId);
            context.Remove(AuditContextKeys.ApprovalOperation);
            context.Remove(AuditContextKeys.RequesterKind);
            context.Remove(AuditContextKeys.RequesterId);
        }
    }

    /// <returns>Null when the operation ignored the cancellation and is still running: its result is unknown.</returns>
    private async Task<ApprovalExecution?> RunAsync(ApprovalRequest request, CurrentPrincipal approver)
    {
        var limit = settings.Current.ExecutionTimeout;
        var timeout = new CancellationTokenSource(limit, time);
        var work = Task.Run(() => StepsAsync(request, approver, timeout.Token), CancellationToken.None);
        try
        {
            return await work.WaitAsync(limit + (limit < MaxGrace ? limit : MaxGrace), time, CancellationToken.None);
        }
        catch (TimeoutException) when (!work.IsCompleted)
        {
            log.Warn(request.Id, request.Operation, "The operation ignores the cancellation; the request stays Executing.");
            // Observed so that a late failure is not an unobserved exception.
            _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return new ApprovalExecution.Failed(TimedOut);
        }
        catch (Exception e)
        {
            log.Warn(request.Id, request.Operation, "The execution threw.", e.GetType().Name);
            return new ApprovalExecution.Failed(ExecutionFailed);
        }
        finally
        {
            // An abandoned operation may still register on the token.
            if (work.IsCompleted) timeout.Dispose();
        }
    }

    private async Task<ApprovalExecution> StepsAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct)
    {
        var credential = request.RequesterKind == RequesterKind.Token
            ? AiCredentialRef.Token(request.RequesterCredentialId)
            : AiCredentialRef.ClientGrant(request.RequesterCredentialId);
        if (await identity.GetAiCredentialPrincipalAsync(credential, ct) is not { } requester)
            return new ApprovalExecution.Failed(ApprovalErrorCodes.RequesterRevoked);

        var operation = operations.Find(request.Operation)
                        ?? throw new InvalidOperationException("The operation is not registered.");
        using var parameters = JsonDocument.Parse(request.ParamsJson);
        if (await operation.PrepareAsync(requester, parameters.RootElement, ct) is ApprovalPreparation.Rejected rejected)
            return new ApprovalExecution.Failed(rejected.Code);
        var current = await operation.FingerprintAsync(parameters.RootElement, ct);
        if (TargetFingerprint.From(current).Json != request.Targets.Json) return new ApprovalExecution.Failed(TargetChanged);

        ct.ThrowIfCancellationRequested();
        return await operation.ExecuteAsync(approver, parameters.RootElement, ct);
    }

    private async Task<ApprovalOutcome> CloseAsync(ApprovalRequest request, CurrentPrincipal approver, ApprovalExecution execution)
    {
        var (transition, outcome) = execution switch
        {
            ApprovalExecution.Succeeded succeeded => Succeed(request, succeeded),
            ApprovalExecution.Failed failed => Fail(request, failed),
            _ => throw new InvalidOperationException("Unknown execution result."),
        };

        var stored = await SaveAsync(request, transition);
        var failure = outcome.FailureCode;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(approver.UserId),
            failure is null ? ApprovalsAuditActions.RequestExecuted : ApprovalsAuditActions.RequestFailed,
            failure is null ? AuditOutcome.Succeeded : AuditOutcome.Failed,
            request.TargetNodeIds is [var node, ..] ? node : null, request.Id,
            failure is null
                ? new Dictionary<string, string> { ["operation"] = request.Operation }
                : new Dictionary<string, string> { ["operation"] = request.Operation, ["reason"] = failure },
            null), CancellationToken.None);

        // What is not stored is not announced, and a failure that may end as Interrupted is not reported as such.
        if (!stored) return failure is null ? outcome : new ApprovalOutcome(ApprovalStatus.Executing);
        await events.PublishAsync(new ApprovalDecided(request.Id, request.OwnerUserId, transition.To.ToString(),
            DecidedBySuperadmin: false), CancellationToken.None);
        return outcome;
    }

    private (ApprovalTransition, ApprovalOutcome) Succeed(ApprovalRequest request, ApprovalExecution.Succeeded succeeded)
    {
        var result = succeeded.Public;
        ApprovalTransition transition;
        try
        {
            transition = request.Succeed(instance.Id, result, time.GetUtcNow());
        }
        catch (Exception e)
        {
            // The operation ran: the request succeeded whatever happens to its result.
            log.Warn(request.Id, request.Operation, "The result cannot be stored.", e.GetType().Name);
            result = Json("""{"unavailable":"result_not_storable"}""");
            transition = request.Succeed(instance.Id, result, time.GetUtcNow());
        }

        return (transition, new ApprovalOutcome(ApprovalStatus.Succeeded, result, ShownOnce: succeeded.ShownOnce));
    }

    private (ApprovalTransition, ApprovalOutcome) Fail(ApprovalRequest request, ApprovalExecution.Failed failed)
    {
        var details = DirectoryFailures.Contains(failed.Code)
            ? Json($$"""{"failureCode":"{{ExecutionFailed}}"}""")
            : failed.Details;
        ApprovalTransition transition;
        try
        {
            transition = request.Fail(instance.Id, failed.Code, details, time.GetUtcNow());
        }
        catch (Exception e)
        {
            log.Warn(request.Id, request.Operation, "The failure details cannot be stored.", e.GetType().Name);
            details = null;
            transition = request.Fail(instance.Id, failed.Code, details, time.GetUtcNow());
        }

        return (transition, new ApprovalOutcome(ApprovalStatus.Failed, details, failed.Code));
    }

    /// <summary>A request left <c>Executing</c> is later marked <c>Interrupted</c> (issue 0274).</summary>
    private async Task<bool> SaveAsync(ApprovalRequest request, ApprovalTransition transition)
    {
        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            try
            {
                if (await repository.TryTransitionAsync(request.Id, request.Version, transition, CancellationToken.None)) return true;
                log.Warn(request.Id, request.Operation, "The request was already closed by someone else.");
                return false;
            }
            catch (Exception e)
            {
                log.Warn(request.Id, request.Operation, "The closing could not be saved.", e.GetType().Name);
                if (attempt < SaveAttempts) await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), time, CancellationToken.None);
            }
        }

        return false;
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
