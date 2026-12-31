using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>An AI credential asks for a sensitive action (approvals.md section 6.1).</summary>
public sealed class RequestApproval(
    ApprovalOperations operations,
    IApprovalRepository repository,
    IApprovalsUnitOfWork unitOfWork,
    IApprovalsEventPublisher events,
    IRequesterLabelSource labels,
    IAuditLog audit,
    IApprovalsSettings settings,
    TimeProvider time)
{
    private static readonly TimeSpan InterruptedWindow = TimeSpan.FromHours(24);

    public async Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
        string? mcpCallId, CancellationToken ct, bool deliverAsTask = false, Func<CancellationToken, Task>? beforePrepare = null)
    {
        ArgumentNullException.ThrowIfNull(requester);
        if (CredentialOf(requester, out var credential) is { } denied)
            return new RequestApprovalResult.Rejected(denied);

        string canonical;
        try
        {
            canonical = CanonicalJson.Canonicalize(parameters);
        }
        catch (CanonicalJsonException)
        {
            return new RequestApprovalResult.Rejected(ApprovalRequestErrorCodes.InvalidRequest);
        }

        if (operations.Find(operation) is not { } handler)
            return new RequestApprovalResult.Rejected(ApprovalRequestErrorCodes.UnknownOperation);

        var key = new Key(requester.UserId, credential.Id, operation, CanonicalJson.Hash(canonical));
        if (await GuardedAsync(key, handler, _ => Task.FromResult<RequestApprovalResult?>(null), ct) is { } early)
            return early;

        // Past the limits and not a duplicate: only now may what the parameters name be put in place. The check that decides is the one below.
        if (beforePrepare is not null)
            await beforePrepare(ct);

        // The code of another module: never under the lock of the owner.
        using var document = JsonDocument.Parse(canonical);
        var normalized = document.RootElement.Clone();
        var preparation = await handler.PrepareAsync(requester, normalized, ct);
        if (preparation is ApprovalPreparation.Rejected rejected)
            return new RequestApprovalResult.Rejected(rejected.Code) { Details = rejected.Details };
        var ok = (ApprovalPreparation.Ok)preparation;

        var label = await labels.GetAsync(credential, ct) ?? FallbackLabel(requester, credential.Id);
        ApprovalRequest? added = null;
        var result = await GuardedAsync(key, handler, async token =>
        {
            added = null;
            var request = ApprovalRequest.Create(new NewApprovalRequest(
                requester.UserId,
                requester.GrantId is null ? RequesterKind.Token : RequesterKind.ClientGrant,
                credential.Id, label, operation, normalized, ok.Targets, ok.TargetNodeIds, ok.Summary)
            {
                RequesterSessionId = requester.SessionId,
                ClientId = requester.ClientId,
                AiText = ok.AiText?.ToJson(),
                McpCallId = mcpCallId,
                DeliveredAsTask = deliverAsTask,
            }, settings.Current.Lifetime, time.GetUtcNow());

            if (!await repository.TryAddAsync(request, token))
            {
                var winner = await repository.FindPendingDuplicateAsync(credential.Id, operation, key.ParamsHash, token)
                             ?? throw new InvalidOperationException("The duplicate request disappeared while it was being read.");
                return new RequestApprovalResult.Existing(await SummaryAsync(winner, token), winner.DeliveredAsTask);
            }

            added = request;
            return new RequestApprovalResult.Created(await SummaryAsync(request, token));
        }, ct);

        if (added is not null)
            await AnnounceAsync(requester, added);
        return result!;
    }

    /// <summary>
    /// Under the owner's lock: expires what is due, then deduplicates and counts, and only then runs <paramref name="then"/>.
    /// </summary>
    private async Task<RequestApprovalResult?> GuardedAsync(Key key, IApprovalOperation handler,
        Func<CancellationToken, Task<RequestApprovalResult?>> then, CancellationToken ct)
    {
        IReadOnlyList<Guid> expired = [];
        var result = await unitOfWork.ExecuteAsync(async token =>
        {
            await repository.LockOwnerAsync(key.Owner, token);
            var now = time.GetUtcNow();
            expired = await repository.ExpirePendingOfOwnerAsync(key.Owner, now, token);

            if (await repository.FindPendingDuplicateAsync(key.Credential, key.Operation, key.ParamsHash, token) is { } duplicate)
                return new RequestApprovalResult.Existing(await SummaryAsync(duplicate, token), duplicate.DeliveredAsTask);

            var limits = settings.Current;
            if (await repository.CountPendingAsync(key.Credential, null, token) >= limits.MaxPendingPerCredential)
                return await TooManyAsync(key.Credential, null, now, token);
            if (await repository.CountPendingAsync(null, key.Owner, token) >= limits.MaxPendingPerUser)
                return await TooManyAsync(null, key.Owner, now, token);
            if (handler.MaxPendingPerCredential is { } max
                && await repository.CountPendingOfOperationAsync(key.Credential, key.Operation, token) >= max)
                return new RequestApprovalResult.Rejected(handler.TooManyPendingCode ?? ApprovalRequestErrorCodes.TooManyPending);
            if (handler.UnsuccessfulLimit is { } unsuccessful
                && await repository.CountUnsuccessfulOfOperationAsync(key.Credential, key.Operation, now - unsuccessful.Window, token) >= unsuccessful.Max)
                return new RequestApprovalResult.Rejected(handler.TooManyPendingCode ?? ApprovalRequestErrorCodes.TooManyPending);

            return await then(token);
        }, ct);

        foreach (var id in expired)
            await events.PublishAsync(new ApprovalExpired(id, key.Owner), CancellationToken.None);
        return result;
    }

    private async Task<RequestApprovalResult?> TooManyAsync(Guid? credential, Guid? owner, DateTimeOffset now, CancellationToken ct)
    {
        var next = await repository.FindNextExpiryAsync(credential, owner, ct);
        var wait = next is { } expiry && expiry > now ? expiry - now : TimeSpan.FromSeconds(1);
        return new RequestApprovalResult.TooMany(wait);
    }

    private async Task<ApprovalSummary> SummaryAsync(ApprovalRequest request, CancellationToken ct) =>
        new(request.Id, request.Operation, request.Status.ToString(), request.Summary, request.CreatedAt, request.ExpiresAt,
            await repository.FindRecentInterruptedAsync(request.RequesterCredentialId, request.Operation, request.ParamsHash,
                time.GetUtcNow() - InterruptedWindow, time.GetUtcNow() - settings.Current.ExecutionTimeout, ct));

    // The request is committed: the caller going away must not lose its audit entry nor its event.
    private async Task AnnounceAsync(CurrentPrincipal requester, ApprovalRequest request)
    {
        var details = new Dictionary<string, string>
        {
            [AuditContextKeys.ApprovalId] = request.Id.ToString(),
            ["operation"] = request.Operation,
            ["paramsHash"] = request.ParamsHash,
            ["credential"] = request.RequesterCredentialId.ToString(),
        };
        if (request.ClientId is { } client) details["client"] = client;
        if (request.McpCallId is { } call) details["mcpCallId"] = call;
        var principal = request.RequesterKind == RequesterKind.Token
            ? AuditPrincipal.Token(requester.PrincipalId, requester.UserId)
            : AuditPrincipal.User(requester.UserId);
        await audit.RecordAsync(new AuditRecord(request.CreatedAt, principal, ApprovalsAuditActions.RequestCreated,
            AuditOutcome.Succeeded, request.TargetNodeIds is [var node, ..] ? node : null, request.Id, details, SourceAddress: null),
            CancellationToken.None);
        await events.PublishAsync(new ApprovalRequested(request.Id, request.OwnerUserId, request.Operation, request.ExpiresAt),
            CancellationToken.None);
    }

    // The order of the checks is the one of the scenarios of issue 0271; what is not recognized is refused.
    internal static string? CredentialOf(CurrentPrincipal requester, out AiCredentialRef credential)
    {
        credential = default!;
        if (requester.SessionKind == SessionKind.Pwa)
            return ApprovalRequestErrorCodes.InteractiveSessionNotAllowed;
        if (requester.Type == PrincipalType.Device || requester.SessionKind == SessionKind.Device)
            return ApprovalRequestErrorCodes.SessionKindNotAllowed;
        if (requester.Type == PrincipalType.Token)
        {
            if (requester.TokenKind != TokenCredentialKind.Ai)
                return ApprovalRequestErrorCodes.TokenKindNotAllowed;
            credential = AiCredentialRef.Token(requester.PrincipalId);
            return null;
        }

        if (requester.SessionKind != SessionKind.OAuthClient || requester.GrantId is not { } grant)
            return ApprovalRequestErrorCodes.SessionKindNotAllowed;
        credential = AiCredentialRef.ClientGrant(grant);
        return null;
    }

    private static string FallbackLabel(CurrentPrincipal requester, Guid credentialId) =>
        requester.ClientId ?? $"Token {credentialId.ToString("N")[^8..]}";

    private sealed record Key(Guid Owner, Guid Credential, string Operation, string ParamsHash);
}
