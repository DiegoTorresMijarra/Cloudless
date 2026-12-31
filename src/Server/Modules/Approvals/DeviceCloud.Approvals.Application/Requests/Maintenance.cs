using System.Globalization;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

// The periodic jobs and the event handlers of approvals.md 6.5. All of them are idempotent and work in batches.

internal static class MaintenancePass
{
    public const int BatchSize = 100;

    /// <summary>
    /// Changes the requests batch by batch, publishes what each one needs and leaves one audit entry with the count. A batch is
    /// already committed when it returns, so the entry and the events do not depend on the cancellation of the caller.
    /// </summary>
    public static async Task<int> RunAsync(Func<int, CancellationToken, Task<IReadOnlyList<ApprovalRef>>> change,
        Func<ApprovalRef, IApprovalsEvent>? toEvent, IApprovalsEventPublisher? events, IAuditLog audit, TimeProvider time,
        string action, string? reason, CancellationToken ct)
    {
        var total = 0;
        try
        {
            IReadOnlyList<ApprovalRef> batch;
            do
            {
                batch = await change(BatchSize, ct);
                total += batch.Count;
                if (toEvent is not null)
                {
                    foreach (var request in batch)
                        await events!.PublishAsync(toEvent(request), CancellationToken.None);
                }
            }
            while (batch.Count == BatchSize);
        }
        finally
        {
            if (total > 0)
            {
                var details = new Dictionary<string, string> { ["count"] = total.ToString(CultureInfo.InvariantCulture) };
                if (reason is not null)
                    details["reason"] = reason;
                await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, action, AuditOutcome.Succeeded,
                    null, null, details, null), CancellationToken.None);
            }
        }

        return total;
    }
}

public sealed class ExpireApprovals(IApprovalRepository repository, IAuditLog audit, IApprovalsEventPublisher events, TimeProvider time)
{
    public Task<int> RunAsync(CancellationToken ct) =>
        MaintenancePass.RunAsync((batch, token) => repository.ExpireDueAsync(time.GetUtcNow(), batch, token),
            x => new ApprovalExpired(x.Id, x.OwnerUserId), events, audit, time, ApprovalsAuditActions.RequestExpired, null, ct);
}

public sealed class MarkInterruptedApprovals(IApprovalRepository repository, ApprovalsInstance instance, IApprovalsSettings settings,
    IAuditLog audit, IApprovalsEventPublisher events, TimeProvider time)
{
    /// <summary>The process is single (ADR-0002): what another instance was executing will not end.</summary>
    public Task<int> RunAtStartupAsync(CancellationToken ct) =>
        InterruptAsync((batch, token) => repository.MarkInterruptedOfOtherInstancesAsync(instance.Id, batch, token), ct);

    /// <summary>
    /// Every execution that has been running for longer than <c>ExecutingStaleAfter</c>, whichever instance started it: a
    /// late result still closes it.
    /// </summary>
    public Task<int> RunAsync(CancellationToken ct) =>
        InterruptAsync((batch, token) => repository.MarkStaleInterruptedAsync(
            time.GetUtcNow() - settings.Current.ExecutingStaleAfter, batch, token), ct);

    private Task<int> InterruptAsync(Func<int, CancellationToken, Task<IReadOnlyList<ApprovalRef>>> change, CancellationToken ct) =>
        MaintenancePass.RunAsync(change,
            x => new ApprovalDecided(x.Id, x.OwnerUserId, nameof(ApprovalStatus.Interrupted), false), events, audit, time,
            ApprovalsAuditActions.RequestInterrupted, null, ct);
}

/// <summary>Cancels with <c>requester_revoked</c> the pending requests that match; there is no event for it.</summary>
public sealed class CancelPendingRequests(IApprovalRepository repository, IAuditLog audit, TimeProvider time)
{
    public Task<int> RunAsync(PendingSelector selector, CancellationToken ct) =>
        MaintenancePass.RunAsync(
            (batch, token) => repository.CancelPendingAsync(selector, ApprovalErrorCodes.RequesterRevoked, time.GetUtcNow(), batch, token),
            null, null, audit, time, ApprovalsAuditActions.RequestCancelled, ApprovalErrorCodes.RequesterRevoked, ct);
}

/// <summary>The requests cancelled and the credentials that could not be checked.</summary>
public sealed record InactiveCredentialsResult(int Cancelled, IReadOnlyList<Exception> Failures);

/// <summary>Covers the events that are lost (there is no outbox, Q36). In doubt it does not cancel.</summary>
public sealed class CancelApprovalsOfInactiveCredentials(IApprovalRepository repository, IIdentityQueries identity,
    CancelPendingRequests cancel)
{
    public async Task<InactiveCredentialsResult> RunAsync(CancellationToken ct)
    {
        var cancelled = 0;
        var failures = new List<Exception>();
        var after = Guid.Empty;
        IReadOnlyList<PendingRequester> requesters;
        do
        {
            requesters = await repository.ListPendingRequestersAsync(after, MaintenancePass.BatchSize, ct);
            foreach (var requester in requesters)
            {
                after = requester.CredentialId;
                try
                {
                    var credential = requester.Kind == RequesterKind.Token
                        ? AiCredentialRef.Token(requester.CredentialId)
                        : AiCredentialRef.ClientGrant(requester.CredentialId);
                    if (await identity.GetAiCredentialPrincipalAsync(credential, ct) is null)
                        cancelled += await cancel.RunAsync(new PendingSelector(CredentialId: requester.CredentialId), ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    failures.Add(e);
                }
            }
        }
        while (requesters.Count == MaintenancePass.BatchSize);

        return new InactiveCredentialsResult(cancelled, failures);
    }
}

/// <summary>Cancels at once what Identity says it has revoked; a lost event is covered by the periodic reconciliation.</summary>
public sealed class RevokedRequesterHandlers(CancelPendingRequests cancel)
    : IIdentityEventHandler<TokenRevoked>, IIdentityEventHandler<ClientGrantRevoked>, IIdentityEventHandler<OAuthClientDisabled>,
      IIdentityEventHandler<UserDeactivated>
{
    public Task HandleAsync(TokenRevoked @event, CancellationToken ct) =>
        cancel.RunAsync(new PendingSelector(CredentialId: @event.TokenId), ct);

    public Task HandleAsync(ClientGrantRevoked @event, CancellationToken ct) =>
        cancel.RunAsync(new PendingSelector(CredentialId: @event.GrantId), ct);

    public Task HandleAsync(OAuthClientDisabled @event, CancellationToken ct) =>
        cancel.RunAsync(new PendingSelector(ClientId: @event.ClientId), ct);

    public Task HandleAsync(UserDeactivated @event, CancellationToken ct) =>
        cancel.RunAsync(new PendingSelector(OwnerUserId: @event.UserId), ct);
}

public sealed class PurgeApprovals(IApprovalRepository repository, IApprovalsSettings settings, TimeProvider time)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var limit = time.GetUtcNow() - TimeSpan.FromDays(settings.Current.RetentionDays);
        var total = 0;
        int purged;
        do
        {
            purged = await repository.PurgeFinishedAsync(limit, MaintenancePass.BatchSize, ct);
            total += purged;
        }
        while (purged == MaintenancePass.BatchSize);

        return total;
    }
}

public sealed class PurgeConfirmationNonces(IConfirmationNonceStore nonces, TimeProvider time)
{
    public Task<int> RunAsync(CancellationToken ct) => nonces.PurgeExpiredAsync(time.GetUtcNow(), ct);
}
