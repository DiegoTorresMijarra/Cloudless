using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Ingest.Application.Interactive;

public sealed record RegisterInteractiveCommand(CurrentPrincipal Principal, Guid? ParentNodeId, IReadOnlyList<RegisterInteractiveElement?>? Items);

/// <summary>One element as the inbound adapter received it, before validation.</summary>
public sealed record RegisterInteractiveElement(
    string? ClientKey, string? RelativePath, long? Size, string? MTime, string? NamePolicy, string? Sha256);

public sealed record RegisteredInteractiveItem(string ClientKey, string? UploadId, string? ErrorCode);

public abstract record RegisterInteractiveResult
{
    private RegisterInteractiveResult() { }

    public sealed record Registered(Guid BatchId, IReadOnlyList<RegisteredInteractiveItem> Items) : RegisterInteractiveResult;

    /// <summary>The whole request is rejected and nothing is registered. <c>Missing</c> only for <c>quota_exceeded</c>.</summary>
    public sealed record Rejected(string Code, IReadOnlyList<QuotaShortfall>? Missing = null) : RegisterInteractiveResult;
}

public static class InteractiveRequestCodes
{
    public const string InvalidBatch = "invalid_batch";
    public const string BatchTooLarge = "batch_too_large";
    public const string TooManyRegisteredUploads = "too_many_registered_uploads";
    public const string QuotaExceeded = "quota_exceeded";
    public const string UploadNotFound = "upload_not_found";
}

/// <summary>Registers a batch of files a user uploads from the PWA (ingest.md 12.3). The session kind is checked by the inbound adapter.</summary>
public sealed class RegisterInteractiveUploads(
    IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IStorageIngestion storage, IIngestSettings settings, TimeProvider time)
{
    public async Task<RegisterInteractiveResult> ExecuteAsync(RegisterInteractiveCommand command, CancellationToken ct)
    {
        // One snapshot of the settings per request (ingest.md 6.1).
        var current = settings.Current;
        var items = command.Items?.Select(i => i is null
            ? null
            : new InteractiveItemRequest(i.ClientKey, i.RelativePath, i.Size, i.MTime, i.NamePolicy, i.Sha256)).ToList();
        if (command.ParentNodeId is not { } parent || !InteractiveBatch.IsWellFormed(items))
            return Rejected(InteractiveRequestCodes.InvalidBatch);
        var requests = items!;
        if (requests.Count > current.InteractiveBatchMaxItems) return Rejected(InteractiveRequestCodes.BatchTooLarge);

        var authorization = await storage.AuthorizeInteractiveUploadAsync(command.Principal, parent, ct);
        if (authorization is not InteractiveAuthorizationResult.Allowed allowed)
            return Rejected(((InteractiveAuthorizationResult.Rejected)authorization).Code);

        var outcomes = InteractiveBatch.Validate(requests, current.MaxFileBytes, allowed.MaxPathSegments,
            name => storage.ValidateName(name) is NameValidationResult.Ok ok ? ok.NormalizedName : null);
        var valid = outcomes.Where(o => o.Item is not null).ToList();

        // Not binding: every Version is checked again when it is created (ingest.md 12.3).
        if (valid.Count > 0)
        {
            var missing = await storage.CheckQuotaAsync(allowed.SpaceId, command.Principal.UserId, valid.Sum(o => o.Item!.Size), ct);
            if (missing.Count > 0) return Rejected(InteractiveRequestCodes.QuotaExceeded, missing);
        }

        var user = new UserId(command.Principal.UserId);
        var batch = Guid.NewGuid();
        var ids = valid.ToDictionary(o => o.ClientKey, _ => UploadId.New(), StringComparer.Ordinal);
        var accepted = valid.Count == 0 || await unitOfWork.ExecuteAsync(async token =>
        {
            await uploads.LockUserRegistrationAsync(user, token);
            if (await uploads.CountOpenInteractiveAsync(user, token) + valid.Count > current.MaxRegisteredUploadsPerUser) return false;
            var now = time.GetUtcNow();
            await uploads.AddManyAsync([.. valid.Select(o => Upload.RegisterInteractive(new NewInteractiveUpload(
                ids[o.ClientKey], user, new CorrelationId(batch), o.ClientKey, new NodeId(parent), o.Item!, now)))], token);
            return true;
        }, ct);
        if (!accepted) return Rejected(InteractiveRequestCodes.TooManyRegisteredUploads);

        return new RegisterInteractiveResult.Registered(batch, [.. outcomes.Select(o =>
            new RegisteredInteractiveItem(o.ClientKey, o.Item is null ? null : ids[o.ClientKey].Value, o.ErrorCode))]);
    }

    private static RegisterInteractiveResult.Rejected Rejected(string code, IReadOnlyList<QuotaShortfall>? missing = null) => new(code, missing);
}

/// <summary>Cancels interactive uploads of their owner (ingest.md 12.7). False means "not found": not yours, not interactive or unknown.</summary>
public sealed class CancelInteractiveUploads(IUploadRepository uploads, IIngestUploads ingest, IAuditLog audit, TimeProvider time)
{
    public async Task<bool> CancelUploadAsync(CurrentPrincipal principal, string uploadId, string? sourceAddress, CancellationToken ct)
    {
        if (await uploads.GetAsync(new UploadId(uploadId), ct) is not { Kind: UploadKind.Interactive } upload) return false;
        if (upload.UserId.Value != principal.UserId)
        {
            await DenyAsync(principal, "uploadId", uploadId, sourceAddress, ct);
            return false;
        }

        await ingest.CancelUploadsAsync([uploadId], CancelReasons.UserCancelled, ct);
        return true;
    }

    public async Task<bool> CancelBatchAsync(CurrentPrincipal principal, Guid batchId, string? sourceAddress, CancellationToken ct)
    {
        var batch = (await uploads.ListByCorrelationAsync(new CorrelationId(batchId), ct))
            .Where(u => u.Kind == UploadKind.Interactive).ToList();
        if (batch.Count == 0) return false;
        if (batch.Any(u => u.UserId.Value != principal.UserId))
        {
            await DenyAsync(principal, "batchId", batchId.ToString(), sourceAddress, ct);
            return false;
        }

        var open = batch.Where(u => !u.IsTerminal).Select(u => u.Id.Value).ToList();
        if (open.Count > 0) await ingest.CancelUploadsAsync(open, CancelReasons.UserCancelled, ct);
        return true;
    }

    private Task DenyAsync(CurrentPrincipal principal, string key, string value, string? sourceAddress, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.User(principal.UserId), IngestAuditActions.AccessDenied,
            AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["reason"] = InteractiveRequestCodes.UploadNotFound, [key] = value }, sourceAddress), ct);
}
