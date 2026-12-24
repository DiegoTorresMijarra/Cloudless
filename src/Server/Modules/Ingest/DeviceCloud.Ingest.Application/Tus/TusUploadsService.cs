using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Status;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application.Tus;

/// <summary>The use cases behind the tus endpoint (ingest.md 6.2 and 6.3). Locks: the upload row, then the admission lock only at creation (6.6).</summary>
public sealed class TusUploadsService(
    IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, IIngestSettings settings,
    IAuditLog audit, TimeProvider time) : ITusUploads
{
    private const int StagingRetryAfterSeconds = 30;
    private static readonly string[] RequiredFields = ["uploadId", "runId", "nodePath", "sha256", "size", "mtime"];

    // ---- creation ----------------------------------------------------------------------------------------------

    private sealed record CreationVerdict(TusFailure? Failure, Upload? Created, AuditRecord? Audit, StagingKey? Key);

    public async Task<TusOutcome<CreatedResource>> CreateResourceAsync(CreateResourceRequest request, CancellationToken ct)
    {
        var s = settings.Current;
        var interactive = request.Caller.DeviceId is null;
        foreach (var field in interactive ? InteractiveRequiredFields : RequiredFields)
            if (!request.Metadata.TryGetValue(field, out var value) || string.IsNullOrEmpty(value))
                return Fail(TusErrorCodes.UploadMetadataMissing, 400, field);

        TusMetadata? metadata = null;
        var sent = default(InteractiveMetadata);
        var parsed = interactive
            ? TryParseInteractive(request.Metadata, out var uploadId, out sent, out var badField)
            : TryParse(request.Metadata, request.UploadLength, out uploadId, out metadata, out badField);
        if (!parsed) return Fail(TusErrorCodes.UploadMetadataMismatch, 400, badField);
        // I16: a registered interactive upload keeps the size it was admitted with; the registration check below still binds it to that size.
        if (!interactive && request.UploadLength > s.MaxFileBytes) return Fail(TusErrorCodes.FileTooLarge, 413);

        var now = time.GetUtcNow();
        var tusId = TusResourceId.New();
        var key = StagingKey.New();

        StagingKey? expired = null;
        var verdict = await unitOfWork.ExecuteAsync(async token =>
        {
            expired = null;
            var upload = await uploads.LockAsync(uploadId, token);
            if (upload is null || UploadAccess.Check(upload, request.Caller) == OwnerCheck.NotFound)
                return new CreationVerdict(new TusFailure(TusErrorCodes.UploadNotFound, 404), null, upload is null ? null : Denied(request.Caller, "upload_not_owned", upload.Id.Value), null);

            // I17: a Receiving upload whose resource expired and that the sweep has not reached is released here, under the same lock (HEAD already answers 404).
            // It is saved before the other checks: the resource stays released even if this creation is refused.
            if (upload.State == UploadState.Receiving)
            {
                var stale = upload.StagingKey;
                if (upload.ExpireInactivity(now, s.UploadInactivityExpiry) == InactivityOutcome.ReturnedToReady)
                {
                    expired = stale;
                    await uploads.UpdateAsync(upload, token);
                }
            }

            switch (upload.State)
            {
                case UploadState.Waiting: return Refuse(new TusFailure(TusErrorCodes.UploadNotReady, 409));
                case UploadState.Receiving or UploadState.Received or UploadState.Finalizing or UploadState.PendingRetry:
                    return Refuse(new TusFailure(TusErrorCodes.UploadInProgress, 409, ResourceId: upload.TusResourceId?.Value));
                case UploadState.Ready: break;
                default: return Refuse(new TusFailure(TusErrorCodes.UploadGone, 410));
            }

            var check = interactive
                ? upload.CheckInteractiveMetadata(sent.Sha256, sent.Size, sent.MTime, request.UploadLength)
                : upload.CheckMetadata(metadata!);
            if (check.MismatchField is { } field)
            {
                var failure = field == MetadataFields.UploadLength
                    ? new TusFailure(TusErrorCodes.UploadLengthMismatch, 400, field)
                    : new TusFailure(TusErrorCodes.UploadMetadataMismatch, 400, field);
                var record = field == MetadataFields.UploadLength ? null : MetadataMismatch(request.Caller, upload.Id.Value, field);
                return new CreationVerdict(failure, null, record, null);
            }
            if (!interactive && upload.Size > s.MaxFileBytes) return Refuse(new TusFailure(TusErrorCodes.FileTooLarge, 413));

            if (request.Caller.DeviceId is { } deviceId)
            {
                var usage = await uploads.GetDeviceUsageAsync(new DeviceId(deviceId), token);
                if (usage.OpenUploads >= s.MaxOpenUploadsPerDevice) return Refuse(new TusFailure(TusErrorCodes.TooManyOpenUploads, 429));
                if (usage.StagedBytes + upload.Size > s.MaxStagedBytesPerDevice) return Refuse(new TusFailure(TusErrorCodes.DeviceStagingLimit, 429));
                await uploads.LockStagingAdmissionAsync(token);
            }
            else
            {
                // Under the admission lock: two creations of the same user cannot both pass the limit.
                await uploads.LockStagingAdmissionAsync(token);
                var usage = await uploads.GetUserUsageAsync(new UserId(request.Caller.UserId), token);
                if (usage.OpenUploads >= s.MaxOpenUploadsPerUser) return Refuse(new TusFailure(TusErrorCodes.TooManyOpenUploads, 429));
                if (usage.StagedBytes + upload.Size > s.MaxStagedBytesPerUser) return Refuse(new TusFailure(TusErrorCodes.UserStagingLimit, 429));
            }

            var free = await staging.GetAvailableBytesAsync(token);
            var committed = await uploads.SumOutstandingStagingBytesAsync(token);
            if (free - committed - upload.Size < s.StagingMinFreeBytes)
                return Refuse(new TusFailure(TusErrorCodes.StagingFull, 503, RetryAfterSeconds: StagingRetryAfterSeconds));

            if (upload.BeginReceiving(tusId, key, now) != CreateResourceOutcome.Created)
                return Refuse(new TusFailure(TusErrorCodes.UploadInProgress, 409));
            if (upload.Size == 0) upload.RecordProgress(0, now); // an empty file is complete as soon as it exists
            await uploads.UpdateAsync(upload, token);
            return new CreationVerdict(null, upload, null, key);
        }, ct);

        // After the commit: a rollback must not lose data. A file that survives this is removed by the orphan sweep (0124).
        if (expired is { } released) await TryDeleteStagingAsync(released.Value);
        if (verdict.Audit is not null) await audit.RecordAsync(verdict.Audit, ct);
        if (verdict.Failure is not null) return TusOutcome<CreatedResource>.Fail(verdict.Failure);

        var created = verdict.Created!;
        try
        {
            await staging.CreateAsync(key.Value, ct);
        }
        catch
        {
            await unitOfWork.ExecuteAsync(async token =>
            {
                var again = await uploads.LockAsync(created.Id, token);
                if (again is not null && again.ReturnToReady(time.GetUtcNow()) == Transition.Applied) await uploads.UpdateAsync(again, token);
                return 0;
            }, CancellationToken.None);
            throw;
        }
        return TusOutcome<CreatedResource>.Ok(new CreatedResource(tusId.Value, created.Id.Value, created.Size, Expires(created, s), created.State == UploadState.Received));

        static CreationVerdict Refuse(TusFailure failure) => new(failure, null, null, null);
    }

    /// <summary>Best effort: the leftover of an expired resource must not fail the creation that replaces it.</summary>
    private async Task TryDeleteStagingAsync(string key)
    {
        try
        {
            await staging.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception)
        {
            // CleanStaging removes it: no upload refers to the key any more.
        }
    }

    private static bool TryParse(IReadOnlyDictionary<string, string> m, long uploadLength, out UploadId uploadId, out TusMetadata? metadata, out string badField)
    {
        uploadId = default; metadata = null; badField = "";
        var rawId = m["uploadId"];
        if (rawId.Length != 22) { badField = "uploadId"; return false; }
        uploadId = new UploadId(rawId);
        if (!Guid.TryParse(m["runId"], out var runId)) { badField = MetadataFields.RunId; return false; }
        var rawHash = m["sha256"];
        if (!TryParseHash(rawHash, out var hash)) { badField = MetadataFields.Sha256; return false; }
        if (!TryParseSize(m["size"], out var size)) { badField = MetadataFields.Size; return false; }
        if (!TryParseTime(m["mtime"], out var mtime)) { badField = MetadataFields.MTime; return false; }
        metadata = new TusMetadata(runId, m["nodePath"], hash!, size, mtime, uploadLength);
        return true;
    }

    private readonly record struct InteractiveMetadata(string? Sha256, long? Size, DateTimeOffset? MTime);

    private static readonly string[] InteractiveRequiredFields = ["uploadId"];

    /// <summary>ingest.md 12.4: <c>runId</c> and <c>nodePath</c> are ignored; the rest are optional.</summary>
    private static bool TryParseInteractive(IReadOnlyDictionary<string, string> m, out UploadId uploadId, out InteractiveMetadata metadata, out string badField)
    {
        uploadId = default; metadata = default; badField = "";
        var rawId = m["uploadId"];
        if (rawId.Length != 22) { badField = "uploadId"; return false; }
        uploadId = new UploadId(rawId);
        string? sha256 = null; long? size = null; DateTimeOffset? mtime = null;
        if (m.TryGetValue("sha256", out var rawHash) && rawHash.Length > 0)
        {
            if (!TryParseHash(rawHash, out sha256)) { badField = MetadataFields.Sha256; return false; }
        }
        if (m.TryGetValue("size", out var rawSize) && rawSize.Length > 0)
        {
            if (!TryParseSize(rawSize, out var value)) { badField = MetadataFields.Size; return false; }
            size = value;
        }
        if (m.TryGetValue("mtime", out var rawTime) && rawTime.Length > 0)
        {
            if (!TryParseTime(rawTime, out var value)) { badField = MetadataFields.MTime; return false; }
            mtime = value;
        }
        metadata = new InteractiveMetadata(sha256, size, mtime);
        return true;
    }

    private static bool TryParseHash(string raw, out string? hex)
    {
        hex = raw.StartsWith("sha256:", StringComparison.Ordinal) && raw.Length == 7 + 64 ? raw[7..].ToLowerInvariant() : null;
        return hex is not null;
    }

    private static bool TryParseSize(string raw, out long size) => long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out size);

    private static bool TryParseTime(string raw, out DateTimeOffset time) => DateTimeOffset.TryParseExact(raw, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);

    // ---- append ------------------------------------------------------------------------------------------------

    private sealed record AppendPlan(TusFailure? Failure, AuditRecord? Audit, string? Key, long Size, string UploadId, UploadId Id);

    public async Task<TusOutcome<AppendedChunk>> AppendChunkAsync(AppendChunkRequest request, CancellationToken ct)
    {
        var s = settings.Current;

        // I6: LastActivityAt is touched before writing, so a concurrent expiry sees the fresh value. A PATCH that declares no bytes does not count (Q82).
        var touch = request.DeclaredLength is not 0;
        var plan = await unitOfWork.ExecuteAsync(async token =>
        {
            var upload = await uploads.LockByTusResourceAsync(new TusResourceId(request.TusId), token);
            if (upload is null) return new AppendPlan(new TusFailure(TusErrorCodes.UploadNotFound, 404), null, null, 0, "", default);
            if (UploadAccess.Check(upload, request.Caller) == OwnerCheck.NotFound)
                return new AppendPlan(new TusFailure(TusErrorCodes.UploadNotFound, 404), Denied(request.Caller, "upload_not_owned", upload.Id.Value), null, 0, "", default);
            var now = time.GetUtcNow();
            switch (upload.State)
            {
                case UploadState.Receiving: break;
                case UploadState.Received or UploadState.Finalizing or UploadState.PendingRetry:
                    return new AppendPlan(new TusFailure(TusErrorCodes.UploadFinalizing, 409), null, null, 0, "", default);
                default: return new AppendPlan(new TusFailure(TusErrorCodes.UploadGone, 410), null, null, 0, "", default);
            }
            if (Expires(upload, s) <= now) return new AppendPlan(new TusFailure(TusErrorCodes.UploadNotFound, 404), null, null, 0, "", default);
            if (touch)
            {
                upload.RecordProgress(upload.Offset, now);
                await uploads.UpdateAsync(upload, token);
            }
            return new AppendPlan(null, null, upload.StagingKey!.Value.Value, upload.Size, upload.Id.Value, upload.Id);
        }, ct);

        if (plan.Audit is not null) await audit.RecordAsync(plan.Audit, ct);
        if (plan.Failure is not null) return TusOutcome<AppendedChunk>.Fail(plan.Failure);
        if (await IsStagingFullAsync(ct)) return Fail<AppendedChunk>(TusErrorCodes.StagingFull, 503, retryAfter: StagingRetryAfterSeconds);

        var maxBytes = Math.Min(s.MaxPatchBytes, plan.Size - request.ExpectedOffset);
        if (maxBytes < 0) return TusOutcome<AppendedChunk>.Fail(new TusFailure(null, 409));
        long newOffset;
        try
        {
            newOffset = await staging.AppendAsync(plan.Key!, request.ExpectedOffset, request.Body, maxBytes, ct);
        }
        catch (StagingOffsetMismatchException)
        {
            return TusOutcome<AppendedChunk>.Fail(new TusFailure(null, 409));
        }
        catch (StagingNotFoundException)
        {
            return Fail<AppendedChunk>(TusErrorCodes.UploadNotFound, 404);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            // A cut connection keeps what was written: record it so HEAD and the DB agree, then let the failure travel.
            await TryRecordFromStagingAsync(plan, s, CancellationToken.None);
            throw;
        }

        var tooLarge = false;
        if (newOffset - request.ExpectedOffset == s.MaxPatchBytes && newOffset < plan.Size)
            tooLarge = await request.Body.ReadAsync(new byte[1], ct) > 0; // the body went on past MaxPatchBytes: cut it (chunked requests)

        var progress = await RecordProgressAsync(plan.Id, newOffset, request.ExpectedOffset, s, ct);
        if (tooLarge) return Fail<AppendedChunk>(TusErrorCodes.PatchTooLarge, 413);
        return TusOutcome<AppendedChunk>.Ok(progress);
    }

    private async Task<AppendedChunk> RecordProgressAsync(UploadId id, long newOffset, long previousOffset, IngestSettingsSnapshot s, CancellationToken ct)
    {
        return await unitOfWork.ExecuteAsync(async token =>
        {
            var upload = await uploads.LockAsync(id, token) ?? throw new InvalidOperationException("The upload vanished while it was being written.");
            if (newOffset > previousOffset && upload.State == UploadState.Receiving && newOffset >= upload.Offset)
            {
                upload.RecordProgress(newOffset, time.GetUtcNow());
                await uploads.UpdateAsync(upload, token);
            }
            return new AppendedChunk(upload.Id.Value, newOffset, upload.Size, Expires(upload, s), upload.State == UploadState.Received);
        }, ct);
    }

    private async Task TryRecordFromStagingAsync(AppendPlan plan, IngestSettingsSnapshot s, CancellationToken ct)
    {
        try
        {
            var length = await staging.GetLengthAsync(plan.Key!, ct);
            await RecordProgressAsync(plan.Id, length, -1, s, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Best effort: HEAD reads the staging length anyway.
        }
    }

    // ---- HEAD and DELETE ---------------------------------------------------------------------------------------

    public async Task<TusOutcome<ResourceInfo>> GetResourceOffsetAsync(TusCaller caller, string tusId, CancellationToken ct)
    {
        var s = settings.Current;
        (TusFailure? failure, ResourceInfo? info, AuditRecord? record, string? key) = await unitOfWork.ExecuteAsync<(TusFailure?, ResourceInfo?, AuditRecord?, string?)>(async token =>
        {
            var upload = await uploads.LockByTusResourceAsync(new TusResourceId(tusId), token);
            if (upload is null) return (new TusFailure(TusErrorCodes.UploadNotFound, 404), null, null, null);
            if (UploadAccess.Check(upload, caller) == OwnerCheck.NotFound)
                return (new TusFailure(TusErrorCodes.UploadNotFound, 404), null, Denied(caller, "upload_not_owned", upload.Id.Value), null);
            if (upload.IsTerminal) return (new TusFailure(TusErrorCodes.UploadGone, 410), null, null, null);
            // HEAD never counts as activity (Q82): nothing is written.
            var expires = Expires(upload, s);
            if (upload.State == UploadState.Receiving && expires <= time.GetUtcNow()) return (new TusFailure(TusErrorCodes.UploadNotFound, 404), null, null, null);
            var offset = upload.State == UploadState.Receiving ? upload.Offset : upload.Size;
            return ((TusFailure?)null, new ResourceInfo(upload.Id.Value, offset, upload.Size, expires, true), (AuditRecord?)null,
                upload.State == UploadState.Receiving ? upload.StagingKey?.Value : null);
        }, ct);

        if (record is not null) await audit.RecordAsync(record, ct);
        if (failure is not null) return TusOutcome<ResourceInfo>.Fail(failure);
        if (key is not null)
        {
            // The staging file is the truth for a Receiving upload: a cut connection leaves more bytes than the last recorded Offset.
            try
            {
                var length = await staging.GetLengthAsync(key, ct);
                info = info! with { Offset = Math.Max(info.Offset, length) };
                // A complete file whose registration was lost (database error, crash between the write and the record) must not stay Receiving until it expires.
                if (length == info.Size && info.Size > 0) await RecordProgressAsync(new UploadId(info.UploadId), length, -1, s, ct);
            }
            catch (StagingNotFoundException) { return Fail<ResourceInfo>(TusErrorCodes.UploadNotFound, 404); }
        }
        return TusOutcome<ResourceInfo>.Ok(info!);
    }

    public async Task<TusOutcome<bool>> TerminateResourceAsync(TusCaller caller, string tusId, CancellationToken ct)
    {
        (TusFailure? failure, AuditRecord? record, string? key) = await unitOfWork.ExecuteAsync<(TusFailure?, AuditRecord?, string?)>(async token =>
        {
            var upload = await uploads.LockByTusResourceAsync(new TusResourceId(tusId), token);
            if (upload is null) return (new TusFailure(TusErrorCodes.UploadNotFound, 404), null, null);
            if (UploadAccess.Check(upload, caller) == OwnerCheck.NotFound)
                return (new TusFailure(TusErrorCodes.UploadNotFound, 404), Denied(caller, "upload_not_owned", upload.Id.Value), null);
            if (upload.IsTerminal) return (new TusFailure(TusErrorCodes.UploadGone, 410), null, null);
            var staged = upload.StagingKey?.Value;
            if (upload.ReturnToReady(time.GetUtcNow()) != Transition.Applied)
                return (new TusFailure(TusErrorCodes.UploadFinalizing, 409), null, null);
            await uploads.UpdateAsync(upload, token);
            return ((TusFailure?)null, (AuditRecord?)null, staged);
        }, ct);

        if (record is not null) await audit.RecordAsync(record, ct);
        if (failure is not null) return TusOutcome<bool>.Fail(failure);
        // After the commit: a rollback must not lose data. A leftover file is cleaned by the orphan sweep (0124).
        if (key is not null) await staging.DeleteAsync(key, ct);
        return TusOutcome<bool>.Ok(true);
    }

    // ---- shared ------------------------------------------------------------------------------------------------

    public async Task<bool> IsStagingFullAsync(CancellationToken ct) =>
        await staging.GetAvailableBytesAsync(ct) < settings.Current.StagingMinFreeBytes;

    public Task RecordDeviceSessionDeniedAsync(string principalType, Guid principalId, Guid userId, string operation, string? sourceAddress, CancellationToken ct)
    {
        var principal = principalType switch
        {
            "device" => AuditPrincipal.Device(principalId, userId),
            "token" => AuditPrincipal.Token(principalId, userId),
            _ => AuditPrincipal.User(userId),
        };
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), principal, IngestAuditActions.AccessDenied, AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["reason"] = TusErrorCodes.DeviceSessionRequired, ["operation"] = operation }, sourceAddress), ct);
    }

    private static DateTimeOffset Expires(Upload upload, IngestSettingsSnapshot s) => upload.LastActivityAt + s.UploadInactivityExpiry;

    private static TusOutcome<T> Fail<T>(string code, int status, string? field = null, int? retryAfter = null) =>
        TusOutcome<T>.Fail(new TusFailure(code, status, field, null, retryAfter));

    private static TusOutcome<CreatedResource> Fail(string code, int status, string? field = null) => Fail<CreatedResource>(code, status, field);

    private AuditRecord Denied(TusCaller caller, string reason, string uploadId) =>
        new(time.GetUtcNow(), UploadAccess.Principal(caller), IngestAuditActions.AccessDenied, AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["reason"] = reason, ["uploadId"] = uploadId }, caller.SourceAddress);

    private AuditRecord MetadataMismatch(TusCaller caller, string uploadId, string field) =>
        new(time.GetUtcNow(), UploadAccess.Principal(caller), IngestAuditActions.MetadataMismatch, AuditOutcome.Failed, null, null,
            new Dictionary<string, string> { ["uploadId"] = uploadId, ["field"] = field }, caller.SourceAddress);
}
