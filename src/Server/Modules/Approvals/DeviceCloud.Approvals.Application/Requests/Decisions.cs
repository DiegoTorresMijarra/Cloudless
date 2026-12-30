using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>The identity of this server process: it is written on the requests that it puts in Executing.</summary>
public sealed record ApprovalsInstance(Guid Id);

/// <summary>
/// The answer to an approval: a <paramref name="Code"/> (with the new <paramref name="View"/> when it is stale), the
/// <paramref name="Outcome"/> of the executor, or <paramref name="Unavailable"/> when this server cannot run it.
/// </summary>
public sealed record ApproveResult(string? Code = null, ApprovalView? View = null, ApprovalOutcome? Outcome = null, bool Unavailable = false, string? Reason = null);

/// <summary>Approve a pending request and hand it to the executor (approvals.md section 6.2, steps 1 to 5).</summary>
public sealed class ApproveRequest(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IApprovalExecutor executor,
    IReauthenticationVerifier reauthentication,
    IApprovalsEventPublisher events,
    IAuditLog audit,
    ApprovalsInstance instance,
    TimeProvider time)
{
    public async Task<ApproveResult> ExecuteAsync(CurrentPrincipal approver, Guid id, int? version, string? paramsHash, string? viewHash,
        string? reauthProof, string? sourceAddress, CancellationToken ct)
    {
        var decision = new Decision(repository, events, audit, time, approver, sourceAddress);
        var (request, refused) = await decision.LoadAsync(id, version, ct);
        if (request is null) return new ApproveResult(refused);

        if (!string.Equals(paramsHash, request.ParamsHash, StringComparison.Ordinal))
            return new ApproveResult(ApprovalErrorCodes.ParamsMismatch);

        if (operations.Find(request.Operation) is not { } operation) return new ApproveResult(Unavailable: true);
        using var parameters = JsonDocument.Parse(request.ParamsJson);
        var view = await operation.DescribeAsync(approver, parameters.RootElement.Clone(), ct);
        if (!string.Equals(viewHash, view.ViewHash, StringComparison.Ordinal))
            return new ApproveResult(ApprovalErrorCodes.Stale, view);

        // Step 4 bis: the proof is spent just before the transition, so that it can never serve twice.
        var sensitive = SensitiveOperations.Require(operation);
        if (sensitive)
        {
            if (string.IsNullOrEmpty(reauthProof)) return new ApproveResult(ApprovalsErrorCodes.ReauthenticationRequired);
            var check = await reauthentication.ConsumeAsync(approver, "approval", request.Id, reauthProof, ct);
            if (check.Failure is { } failure)
                return new ApproveResult(ApprovalsErrorCodes.ReauthenticationInvalid, Reason: Name(failure));
        }

        var previous = request.Version;
        var now = time.GetUtcNow();
        if (request.IsExpired(now)) return new ApproveResult(await decision.ExpireAsync(request));
        var transition = request.Approve(approver.UserId, approver.SessionId!.Value, instance.Id, reauthenticated: sensitive, now);
        // From the moment the decision is stored, the client going away cancels nothing.
        if (!await repository.TryTransitionAsync(request.Id, previous, transition, CancellationToken.None))
            return new ApproveResult(await decision.LostAsync(request.Id));

        await decision.AuditAsync(ApprovalsAuditActions.RequestApproved, AuditOutcome.Succeeded, request,
            new Dictionary<string, string>
            {
                ["operation"] = request.Operation,
                ["paramsHash"] = request.ParamsHash,
                ["reauthenticated"] = sensitive ? "true" : "false",
            });
        return new ApproveResult(Outcome: await executor.ExecuteAsync(request, approver, view.Shown, CancellationToken.None));
    }

    private static string Name(ReauthenticationFailure failure) => failure switch
    {
        ReauthenticationFailure.Expired => "expired",
        ReauthenticationFailure.Consumed => "consumed",
        ReauthenticationFailure.OtherSession => "other_session",
        ReauthenticationFailure.OtherTarget => "other_target",
        _ => "unknown",
    };
}

/// <summary>Reject a pending request: nothing runs. Returns the error code, or null.</summary>
public sealed class RejectRequest(IApprovalRepository repository, IApprovalsEventPublisher events, IAuditLog audit, TimeProvider time)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal approver, Guid id, int? version, string? sourceAddress, CancellationToken ct)
    {
        var decision = new Decision(repository, events, audit, time, approver, sourceAddress);
        var (request, refused) = await decision.LoadAsync(id, version, ct, superadminMayDecide: true);
        if (request is null) return refused;

        var previous = request.Version;
        var now = time.GetUtcNow();
        if (request.IsExpired(now)) return await decision.ExpireAsync(request);
        var transition = request.Reject(approver.UserId, approver.SessionId!.Value, now);
        if (!await repository.TryTransitionAsync(request.Id, previous, transition, CancellationToken.None))
            return await decision.LostAsync(request.Id);

        var foreign = request.OwnerUserId != approver.UserId;
        var details = new Dictionary<string, string> { ["operation"] = request.Operation };
        if (foreign)
        {
            details["owner"] = request.OwnerUserId.ToString();
            details["credential"] = request.RequesterCredentialId.ToString();
            if (request.ClientId is { } client) details["client"] = client;
        }

        await decision.AuditAsync(foreign ? ApprovalsAuditActions.RequestRejectedBySuperadmin : ApprovalsAuditActions.RequestRejected,
            AuditOutcome.Succeeded, request, details);
        await events.PublishAsync(
            new ApprovalDecided(request.Id, request.OwnerUserId, nameof(ApprovalStatus.Rejected), transition.DecidedBySuperadmin == true),
            CancellationToken.None);
        return null;
    }
}

/// <summary>The owner saw that the superadmin rejected a request (Q113). Returns the error code, or null.</summary>
public sealed class AcknowledgeApprovalNotice(IApprovalRepository repository, IApprovalsEventPublisher events, IAuditLog audit, TimeProvider time)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, Guid id, string? sourceAddress, CancellationToken ct)
    {
        var decision = new Decision(repository, events, audit, time, principal, sourceAddress);
        var (request, refused) = await decision.LoadOwnAsync(id, ct);
        if (request is null) return refused;

        // Changes nothing when there is no notice or it was already seen, and leaves the version alone.
        await repository.AcknowledgeAsync(request.Id, time.GetUtcNow(), ct);
        return null;
    }
}

/// <summary>The checks that approving and rejecting share.</summary>
internal sealed class Decision(
    IApprovalRepository repository,
    IApprovalsEventPublisher events,
    IAuditLog audit,
    TimeProvider time,
    CurrentPrincipal approver,
    string? sourceAddress)
{
    public async Task<(ApprovalRequest? Request, string? Code)> LoadAsync(
        Guid id, int? version, CancellationToken ct, bool superadminMayDecide = false)
    {
        var (request, refused) = await FindAsync(id, ct);
        if (request is null) return (null, refused);
        if (request.OwnerUserId != approver.UserId)
        {
            var superadmin = approver.Role == GlobalRole.Superadmin;
            if (!superadmin || !superadminMayDecide)
                return (null, await DenyAsync(request, superadmin ? ApprovalErrorCodes.OwnerOnly : ApprovalErrorCodes.NotFound));
        }

        if (version is null) return (null, ApprovalErrorCodes.VersionRequired);
        if (request.Status == ApprovalStatus.Expired) return (null, ApprovalErrorCodes.Expired);
        if (request.Status != ApprovalStatus.Pending) return (null, ApprovalErrorCodes.NotPending);
        if (request.IsExpired(time.GetUtcNow())) return (null, await ExpireAsync(request));
        return request.Version == version ? (request, null) : (null, ApprovalErrorCodes.VersionMismatch);
    }

    /// <summary>A request of the principal's own: for everybody else, the superadmin included, it does not exist.</summary>
    public async Task<(ApprovalRequest? Request, string? Code)> LoadOwnAsync(Guid id, CancellationToken ct)
    {
        var (request, refused) = await FindAsync(id, ct);
        if (request is null) return (null, refused);
        return request.OwnerUserId == approver.UserId ? (request, null) : (null, await DenyAsync(request, ApprovalErrorCodes.NotFound));
    }

    private async Task<(ApprovalRequest? Request, string? Code)> FindAsync(Guid id, CancellationToken ct)
    {
        // Only a person in the web application decides; never a Token or the Session of an AI.
        if (approver is not { Type: PrincipalType.User, SessionKind: SessionKind.Pwa, SessionId: not null })
            return (null, ApprovalErrorCodes.InteractiveSessionRequired);

        var request = await repository.GetAsync(id, ct);
        return request is null ? (null, ApprovalErrorCodes.NotFound) : (request, null);
    }

    private async Task<string> DenyAsync(ApprovalRequest request, string code)
    {
        await AuditAsync(ApprovalsAuditActions.AccessDenied, AuditOutcome.Denied, request,
            new Dictionary<string, string> { ["reason"] = code });
        return code;
    }

    /// <summary>Stores the expiry that nobody had stored yet.</summary>
    public async Task<string> ExpireAsync(ApprovalRequest request)
    {
        var previous = request.Version;
        var transition = request.Expire(time.GetUtcNow());
        if (!await repository.TryTransitionAsync(request.Id, previous, transition, CancellationToken.None))
            return await LostAsync(request.Id);
        await events.PublishAsync(new ApprovalExpired(request.Id, request.OwnerUserId), CancellationToken.None);
        return ApprovalErrorCodes.Expired;
    }

    /// <summary>The conditional update changed no row: says why, reading the request again.</summary>
    public async Task<string> LostAsync(Guid id)
    {
        var current = await repository.GetAsync(id, CancellationToken.None);
        if (current is null) return ApprovalErrorCodes.NotFound;
        if (current.Status == ApprovalStatus.Expired) return ApprovalErrorCodes.Expired;
        if (current.Status != ApprovalStatus.Pending) return ApprovalErrorCodes.NotPending;
        return current.IsExpired(time.GetUtcNow()) ? await ExpireAsync(current) : ApprovalErrorCodes.VersionMismatch;
    }

    public Task AuditAsync(string action, AuditOutcome outcome, ApprovalRequest request, Dictionary<string, string> details)
    {
        details[AuditContextKeys.ApprovalId] = request.Id.ToString(); // the audit query chains by it (authorization.md §8.4)
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(approver.UserId), action, outcome,
            request.TargetNodeIds is [var node, ..] ? node : null, request.Id, details, sourceAddress), CancellationToken.None);
    }
}
