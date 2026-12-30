using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>What the credential that asked may know of its request: nothing of the targets, nor of who decided.</summary>
public sealed record RequesterApproval(Guid ApprovalId, string Operation, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset? DecidedAt, JsonElement? Result, string? FailureCode);

/// <summary>A request as its own credential reads it (approvals.md section 5).</summary>
public sealed class GetApprovalForRequester(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public async Task<ApprovalQueryResult<RequesterApproval>> ExecuteAsync(CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        var (request, code) = await OwnRequest.FindAsync(repository, audit, time, principal, id, ct);
        if (request is null) return new ApprovalQueryResult<RequesterApproval>(null, code);

        var result = request.ResultJson is { } json ? JsonSerializer.Deserialize<JsonElement>(json) : (JsonElement?)null;
        return new ApprovalQueryResult<RequesterApproval>(new RequesterApproval(
            request.Id,
            request.Operation,
            Reading.Name(Reading.StatusAt(request, time.GetUtcNow())),
            request.CreatedAt,
            request.ExpiresAt,
            request.DecidedAt,
            result,
            // From the stored result, never the column: that one may say what is hidden from the requester.
            result is { ValueKind: JsonValueKind.Object } stored && stored.TryGetProperty("failureCode", out var failure)
                ? failure.GetString()
                : null));
    }
}

/// <summary>The credential withdraws its own pending request. Returns the error code, or null.</summary>
public sealed class CancelApproval(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public async Task<string?> ExecuteAsync(CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        var (request, code) = await OwnRequest.FindAsync(repository, audit, time, principal, id, ct);
        if (request is null) return code;

        var now = time.GetUtcNow();
        if (request.Status != ApprovalStatus.Pending || request.IsExpired(now)) return ApprovalErrorCodes.NotPending;

        var previous = request.Version;
        var transition = request.Cancel(null, now);
        if (!await repository.TryTransitionAsync(request.Id, previous, transition, CancellationToken.None))
            return ApprovalErrorCodes.NotPending;

        await audit.RecordAsync(OwnRequest.Audit(time, principal, ApprovalsAuditActions.RequestCancelled, AuditOutcome.Succeeded,
            request, new Dictionary<string, string> { ["operation"] = request.Operation }), CancellationToken.None);
        return null;
    }
}

internal static class OwnRequest
{
    /// <summary>For any other credential, even of the same user, the request does not exist.</summary>
    public static async Task<(ApprovalRequest? Request, string? Code)> FindAsync(IApprovalRepository repository, IAuditLog audit,
        TimeProvider time, CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        if (RequestApproval.CredentialOf(principal, out var credential) is { } denied) return (null, denied);

        var request = await repository.GetAsync(id, ct);
        if (request is null) return (null, ApprovalErrorCodes.NotFound);

        var kind = credential.Type == AiCredentialType.Token ? RequesterKind.Token : RequesterKind.ClientGrant;
        if (request.RequesterKind == kind && request.RequesterCredentialId == credential.Id) return (request, null);

        await audit.RecordAsync(Audit(time, principal, ApprovalsAuditActions.AccessDenied, AuditOutcome.Denied, request,
            new Dictionary<string, string> { ["reason"] = ApprovalErrorCodes.NotFound }), CancellationToken.None);
        return (null, ApprovalErrorCodes.NotFound);
    }

    public static AuditRecord Audit(TimeProvider time, CurrentPrincipal principal, string action, AuditOutcome outcome,
        ApprovalRequest request, Dictionary<string, string> details) =>
        new(time.GetUtcNow(),
            principal.Type == PrincipalType.Token
                ? AuditPrincipal.Token(principal.PrincipalId, principal.UserId)
                : AuditPrincipal.User(principal.UserId),
            action, outcome, request.TargetNodeIds is [var node, ..] ? node : null, request.Id, details, SourceAddress: null);
}
