using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>What the credential that asked may know of its request: nothing of the targets, nor of who decided.</summary>
public sealed record RequesterApproval(Guid ApprovalId, string Operation, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset? DecidedAt, JsonElement? Result, string? FailureCode);

/// <summary>A request as its own credential reads it (approvals.md section 5).</summary>
public sealed class GetApprovalForRequester(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public Task<ApprovalQueryResult<RequesterApproval>> ExecuteAsync(CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        _ = (repository, audit, time);
        return Task.FromResult(new ApprovalQueryResult<RequesterApproval>(null, "not_implemented"));
    }
}

/// <summary>The credential withdraws its own pending request. Returns the error code, or null.</summary>
public sealed class CancelApproval(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public Task<string?> ExecuteAsync(CurrentPrincipal principal, Guid id, CancellationToken ct)
    {
        _ = (repository, audit, time);
        return Task.FromResult<string?>("not_implemented");
    }
}
