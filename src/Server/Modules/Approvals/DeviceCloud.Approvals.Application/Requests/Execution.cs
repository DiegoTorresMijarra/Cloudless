using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>
/// Runs an approved request (approvals.md section 6.2, steps 5 to 9) until the operation ends. Nothing of the caller cancels
/// it: only <c>ExecutionTimeout</c> cuts the run. <see cref="DetachedApprovalExecutor"/> answers the caller meanwhile.
/// </summary>
public sealed class ApprovalExecutor(
    ApprovalOperations operations, IApprovalRepository repository, IIdentityQueries identity, IApprovalsSettings settings,
    IAuditLog audit, IAuditContext context, IApprovalsEventPublisher events, IExecutionLog log, ApprovalsInstance instance,
    TimeProvider time)
{
    private const string ExecutionFailed = "execution_failed";
    private const string TimedOut = "timeout";
    private const string TargetChanged = "approval_target_changed";
    private const int SaveAttempts = 3;


    public async Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown, CancellationToken ct)
    {
        context.Set(AuditContextKeys.ApprovalId, request.Id.ToString());
        context.Set(AuditContextKeys.ApprovalOperation, request.Operation);
        context.Set(AuditContextKeys.RequesterKind, request.RequesterKind.ToString());
        context.Set(AuditContextKeys.RequesterId, request.RequesterCredentialId.ToString());
        try
        {
            return await CloseAsync(request, approver, await RunAsync(request, approver, shown));
        }
        finally
        {
            context.Remove(AuditContextKeys.ApprovalId);
            context.Remove(AuditContextKeys.ApprovalOperation);
            context.Remove(AuditContextKeys.RequesterKind);
            context.Remove(AuditContextKeys.RequesterId);
        }
    }

    private async Task<ApprovalExecution> RunAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown)
    {
        using var timeout = new CancellationTokenSource(settings.Current.ExecutionTimeout, time);
        try
        {
            return await StepsAsync(request, approver, shown, timeout.Token);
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
    }

    private async Task<ApprovalExecution> StepsAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown, CancellationToken ct)
    {
        var credential = request.RequesterKind == RequesterKind.Token
            ? AiCredentialRef.Token(request.RequesterCredentialId)
            : AiCredentialRef.ClientGrant(request.RequesterCredentialId);
        if (await identity.GetAiCredentialPrincipalAsync(credential, ct) is not { } requester)
            return new ApprovalExecution.Failed(ApprovalErrorCodes.RequesterRevoked);

        var operation = operations.Find(request.Operation)
                        ?? throw new InvalidOperationException("The operation is not registered.");
        var parameters = Json(request.ParamsJson);
        var rejected = await operation.PrepareAsync(requester, parameters, ct) as ApprovalPreparation.Rejected;
        if (rejected is { TargetChanged: false })
            return new ApprovalExecution.Failed(rejected.Code);
        if (rejected is not null || TargetFingerprint.From(await operation.FingerprintAsync(parameters, ct)).Json != request.Targets.Json)
            return new ApprovalExecution.Failed(TargetChanged) { HiddenFromRequester = operation.HidesTargetChange };

        ct.ThrowIfCancellationRequested();
        // Before it runs: what is deleted can no longer be looked at afterwards.
        var withheld = await operation.WithheldFromRequesterAsync(requester, parameters, ct);
        return await operation.ExecuteShownAsync(approver, parameters, shown, ct) with { WithheldFromRequester = withheld };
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
        try
        {
            await events.PublishAsync(new ApprovalDecided(request.Id, request.OwnerUserId, transition.To.ToString(),
                DecidedBySuperadmin: false), CancellationToken.None);
        }
        catch (Exception e)
        {
            // What the operation shows only once must reach the approver whatever happens to the event.
            log.Warn(request.Id, request.Operation, "The result could not be announced.", e.GetType().Name);
        }

        return outcome;
    }

    private (ApprovalTransition, ApprovalOutcome) Succeed(ApprovalRequest request, ApprovalExecution.Succeeded succeeded)
    {
        var result = succeeded.Public;
        ApprovalTransition transition;
        try
        {
            transition = request.Succeed(instance.Id, Reading.Marked(result, succeeded.WithheldFromRequester), time.GetUtcNow());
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
        // What the requester may read is written on purpose; what only the owner sees keeps the operation's details.
        var hidden = failed.HiddenFromRequester ? Json($$"""{"failureCode":"{{ExecutionFailed}}"}""") : (JsonElement?)null;
        var details = hidden ?? failed.Details;
        var stored = hidden ?? Reading.WithFailureCode(failed.Details, failed.Code);
        ApprovalTransition transition;
        try
        {
            transition = request.Fail(instance.Id, failed.Code,
                hidden ?? Reading.Marked(stored, failed.WithheldFromRequester), time.GetUtcNow());
        }
        catch (Exception e)
        {
            log.Warn(request.Id, request.Operation, "The failure details cannot be stored.", e.GetType().Name);
            details = hidden;
            transition = request.Fail(instance.Id, failed.Code, hidden ?? Reading.WithFailureCode(null, failed.Code), time.GetUtcNow());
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
                if (attempt > 1 && await IsSavedAsync(request.Id, transition)) return true;
                log.Warn(request.Id, request.Operation, "The request was already closed by someone else.");
                return false;
            }
            catch (Exception e)
            {
                log.Warn(request.Id, request.Operation, "The closing could not be saved.", e.GetType().Name);
                if (attempt < SaveAttempts) await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), time, CancellationToken.None);
            }
        }

        try
        {
            return await IsSavedAsync(request.Id, transition);
        }
        catch (Exception e)
        {
            log.Warn(request.Id, request.Operation, "The closing cannot be checked.", e.GetType().Name);
            return false;
        }
    }

    /// <summary>An attempt that threw may have committed.</summary>
    private async Task<bool> IsSavedAsync(Guid id, ApprovalTransition transition) =>
        await repository.GetAsync(id, CancellationToken.None) is { } stored
        && stored.Status == transition.To && stored.ExecutingInstanceId == instance.Id;

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
