#pragma warning disable CS9113 // skeleton
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

public sealed class ExpireApprovals(IApprovalRepository repository, IAuditLog audit, IApprovalsEventPublisher events, TimeProvider time)
{
    public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
}

public sealed class MarkInterruptedApprovals(IApprovalRepository repository, ApprovalsInstance instance, IApprovalsSettings settings,
    IAuditLog audit, IApprovalsEventPublisher events, TimeProvider time)
{
    public Task<int> RunAtStartupAsync(CancellationToken ct) => Task.FromResult(0);

    public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
}

/// <summary>The requests cancelled and the credentials that could not be checked.</summary>
public sealed record InactiveCredentialsResult(int Cancelled, IReadOnlyList<Exception> Failures);

public sealed class CancelApprovalsOfInactiveCredentials(IApprovalRepository repository, IIdentityQueries identity,
    CancelPendingRequests cancel)
{
    public Task<InactiveCredentialsResult> RunAsync(CancellationToken ct) => Task.FromResult(new InactiveCredentialsResult(0, []));
}

public sealed class CancelPendingRequests(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public Task<int> RunAsync(PendingSelector selector, CancellationToken ct) => Task.FromResult(0);
}

/// <summary>Cancels at once what Identity says it has revoked; a lost event is covered by the periodic reconciliation.</summary>
public sealed class RevokedRequesterHandlers(CancelPendingRequests cancel)
    : IIdentityEventHandler<TokenRevoked>, IIdentityEventHandler<ClientGrantRevoked>, IIdentityEventHandler<OAuthClientDisabled>,
      IIdentityEventHandler<UserDeactivated>
{
    public Task HandleAsync(TokenRevoked @event, CancellationToken ct) => Task.CompletedTask;

    public Task HandleAsync(ClientGrantRevoked @event, CancellationToken ct) => Task.CompletedTask;

    public Task HandleAsync(OAuthClientDisabled @event, CancellationToken ct) => Task.CompletedTask;

    public Task HandleAsync(UserDeactivated @event, CancellationToken ct) => Task.CompletedTask;
}

public sealed class PurgeApprovals(IApprovalRepository repository, IApprovalsSettings settings, TimeProvider time)
{
    public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
}

public sealed class PurgeConfirmationNonces(IConfirmationNonceStore nonces, TimeProvider time)
{
    public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
}
