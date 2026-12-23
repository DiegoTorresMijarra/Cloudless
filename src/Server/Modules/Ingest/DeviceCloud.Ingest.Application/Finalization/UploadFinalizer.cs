using System.Collections.Concurrent;
using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Status;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Ingest.Application.Finalization;

/// <summary>What a finalized upload produced. <see cref="Result"/> is <c>created</c>, <c>unchanged</c> or <c>superseded</c>.</summary>
public sealed record FinalizedUpload(string Result, Guid? VersionId, Guid? NodeId);

/// <summary>Finalization of a received upload (ingest.md 6.4): hash, Blob, Version. Every step is idempotent and none keeps a transaction open.</summary>
public interface IUploadFinalizer
{
    Task<TusOutcome<FinalizedUpload>> FinalizeAsync(string uploadId, TusCaller caller, CancellationToken ct);
}

/// <summary>
/// Applies the single rule of backup.md 6.12 for the reservation of each Ejecución: extend to <c>now + horizon</c> when less than half of the horizon is left
/// and at most once per <c>ReservationExtendInterval</c>. Ingest cannot read the expiry Storage holds, so it remembers the one it set itself (in memory);
/// a reservation Ingest has not extended yet counts as due, which is safe because Storage never moves an expiry back.
/// </summary>
public sealed class ReservationExtensionTracker
{
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, DateTimeOffset ExpiresAt)> last = new();

    /// <summary>True (and remembers the new expiry) when the reservation is due for an extension.</summary>
    public bool TryClaim(Guid correlation, DateTimeOffset now, TimeSpan horizon, TimeSpan interval)
    {
        if (last.Count > 4096)
            foreach (var (key, entry) in last)
                if (now - entry.At > TimeSpan.FromDays(2)) last.TryRemove(key, out _);
        while (true)
        {
            if (!last.TryGetValue(correlation, out var previous))
            {
                if (last.TryAdd(correlation, (now, now + horizon))) return true;
                continue;
            }
            if (now - previous.At < interval) return false;
            if (previous.ExpiresAt - now >= horizon / 2) return false;
            if (last.TryUpdate(correlation, (now, now + horizon), previous)) return true;
        }
    }
}

public sealed class UploadFinalizer(
    IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, IIngestSettings settings,
    IStorageIngestion storage, IIdentityQueries identity, IIngestEventPublisher events, IAuditLog audit,
    ReservationExtensionTracker extensions, TimeProvider time) : IUploadFinalizer
{
    private const int PendingRetryAfterSeconds = 30;

    private sealed record Claim(Upload Upload, FinalizeToken Token, TusOutcome<FinalizedUpload>? Early);

    public async Task<TusOutcome<FinalizedUpload>> FinalizeAsync(string uploadId, TusCaller caller, CancellationToken ct)
    {
        var s = settings.Current;
        var id = new UploadId(uploadId);
        var token = FinalizeToken.New();
        var claim = await unitOfWork.ExecuteAsync(async c =>
        {
            var upload = await uploads.LockAsync(id, c);
            if (upload is null || UploadAccess.Check(upload, caller) == OwnerCheck.NotFound)
                return new Claim(null!, token, Fail(TusErrorCodes.UploadNotFound, 404));
            switch (upload.State)
            {
                case UploadState.Received or UploadState.PendingRetry:
                    if (upload.ClaimFinalization(token, time.GetUtcNow(), s.FinalizeLease) == Transition.Rejected)
                        return new Claim(upload, token, Fail(TusErrorCodes.UploadFinalizing, 202));
                    await uploads.UpdateAsync(upload, c);
                    return new Claim(upload, token, null);
                case UploadState.Finalizing:
                    return new Claim(upload, token, Fail(TusErrorCodes.UploadFinalizing, 202));
                case UploadState.Committed:
                    return new Claim(upload, token, TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload(Wire(upload.Result ?? UploadResult.Created), upload.VersionId, upload.NodeId?.Value)));
                case UploadState.Cancelled:
                    return new Claim(upload, token, Fail(TusErrorCodes.UploadGone, 410));
                case UploadState.HashMismatch:
                    return new Claim(upload, token, Fail(TusErrorCodes.HashMismatch, 460));
                case UploadState.Failed:
                    return new Claim(upload, token, FailureOf(upload.FailureCode ?? ""));
                default:
                    return new Claim(upload, token, Fail(TusErrorCodes.UploadNotReceived, 409));
            }
        }, ct);
        if (claim.Early is { } early) return early;

        var u = claim.Upload;
        using var renewal = new CancellationTokenSource();
        var renewer = RenewLoopAsync(id, token, u, s, renewal.Token);
        try
        {
            return await WorkAsync(id, token, u, caller, s, ct);
        }
        finally
        {
            await renewal.CancelAsync();
            await renewer;
        }
    }

    private async Task<TusOutcome<FinalizedUpload>> WorkAsync(UploadId id, FinalizeToken token, Upload snapshot, TusCaller caller, IngestSettingsSnapshot s, CancellationToken ct)
    {
        // I2: a previous attempt may have committed the Version and died before recording it. Nothing is redone then, not even the folders.
        if (await storage.FindCommittedVersionAsync(snapshot.Id.Value, snapshot.Kind == UploadKind.Interactive, ct) is { } replayed)
            return await CommittedAsync(id, token, snapshot, replayed, ct);
        await ExtendReservationAsync(snapshot, s, ct);
        var key = snapshot.StagingKey!.Value.Value;

        // 1. hash the staging file by streaming
        string actual;
        try
        {
            if (await staging.GetLengthAsync(key, ct) != snapshot.Size) return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.SizeMismatch, ct);
            await using var stream = await staging.OpenReadAsync(key, ct);
            actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
        }
        catch (StagingNotFoundException)
        {
            return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.SizeMismatch, ct);
        }
        var interactive = snapshot.Kind == UploadKind.Interactive;
        if (snapshot.Sha256 is not null && !string.Equals(actual, snapshot.Sha256, StringComparison.OrdinalIgnoreCase)) return await HashMismatchAsync(id, token, snapshot, caller, ct);

        // 2. store the Blob, retrying while Storage is unavailable or busy
        var stored = BlobStoreResult.Unavailable;
        for (var attempt = 0; attempt <= s.StoreRetryAttempts; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromTicks(s.StoreRetryBaseDelay.Ticks * (long)Math.Pow(4, attempt - 1)), time, ct);
            try
            {
                await using var stream = await staging.OpenReadAsync(key, ct);
                stored = await storage.StoreBlobAsync(actual, stream, snapshot.Size, ct);
            }
            catch (StagingNotFoundException)
            {
                return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.SizeMismatch, ct);
            }
            if (stored is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent or BlobStoreResult.HashMismatch) break;
        }
        if (stored == BlobStoreResult.HashMismatch) return await HashMismatchAsync(id, token, snapshot, caller, ct);
        if (stored is BlobStoreResult.Unavailable or BlobStoreResult.Busy)
            return await PendingRetryAsync(id, token, stored == BlobStoreResult.Busy ? UploadFailureCodes.StorageBusy : UploadFailureCodes.BlobUnavailable, ct);

        // 3. before the commit: a requested cancellation or a Device that is no longer active wins
        // An interactive upload has no Device: the request that finalizes is already an active Pwa Session of its owner (ingest.md 12.5).
        var deviceActive = interactive || await identity.GetDeviceSummaryAsync(caller.DeviceId ?? Guid.Empty, ct) is { Status: IdentityDeviceStatus.Active };
        var gate = await unitOfWork.ExecuteAsync(async c =>
        {
            var upload = await uploads.LockAsync(id, c);
            if (upload is null) return (PreCommitCheck.LeaseLost, (string?)null);
            var now = time.GetUtcNow();
            if (!deviceActive && !upload.CancelRequested && upload.FinalizeToken == token) upload.Cancel(CancelReasons.DeviceNotActive, now);
            var check = upload.CheckBeforeCommit(token, now);
            var hashKept = check == PreCommitCheck.Proceed && interactive && upload.RecordComputedHash(token, actual) == Transition.Applied;
            if (check == PreCommitCheck.Cancelled || hashKept) await uploads.UpdateAsync(upload, c);
            return (check, upload.CancelReason);
        }, ct);
        if (gate.Item1 == PreCommitCheck.LeaseLost) return Fail(TusErrorCodes.UploadFinalizing, 202);
        if (gate.Item1 == PreCommitCheck.Cancelled)
        {
            await DeleteStagingAsync(key, ct);
            if (gate.Item2 == CancelReasons.DeviceNotActive)
                await events.PublishAsync(new UploadFailed(snapshot.Id.Value, snapshot.CorrelationId.Value, snapshot.GrantKey, CancelReasons.DeviceNotActive, EventKind(snapshot)), ct);
            return Fail(TusErrorCodes.UploadGone, 410);
        }

        // 4. folder path and Version, with the reservation and the share of the grant
        var principal = interactive
            ? new CurrentPrincipal(PrincipalType.User, caller.UserId, caller.UserId, caller.Role, null, null, SessionKind.Pwa)
            : new CurrentPrincipal(PrincipalType.Device, caller.DeviceId ?? Guid.Empty, caller.UserId, GlobalRole.User, null, null, SessionKind.Device);
        var parent = snapshot.BaseNodeId.Value;
        if (snapshot.RelativeDirectory.Length > 0)
        {
            switch (await storage.EnsureFolderPathAsync(principal, snapshot.BaseNodeId.Value, snapshot.RelativeDirectory, ct))
            {
                case FolderResult.Ok ok: parent = ok.FolderNodeId; break;
                case FolderResult.NameConflict: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.NameConflict, ct);
                case FolderResult.NodeInTrash: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.NodeInTrash, ct);
                case FolderResult.Denied: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.Denied, ct);
                case FolderResult.Busy: return await PendingRetryAsync(id, token, UploadFailureCodes.StorageBusy, ct);
                case FolderResult.Invalid invalid: return await FailAsync(id, token, snapshot, caller, invalid.Code, ct);
            }
        }
        var request = new CommitVersionRequest(parent, snapshot.FileName, actual, snapshot.Size, snapshot.SourceMTime, caller.DeviceId,
            snapshot.QuotaReservationId?.Value, snapshot.ReservedShareBytes, IdempotencyKey: snapshot.Id.Value);
        if (interactive) request = request with { NamePolicy = PolicyOf(snapshot.NamePolicy), MakeCurrent = true };
        var committed = await storage.CommitVersionAsync(principal, request, ct);
        switch (committed)
        {
            case CommitVersionResult.Created c:
                return await CommittedAsync(id, token, snapshot, c, ct);
            case CommitVersionResult.Unchanged:
                return await CommitAsync(id, token, snapshot, UploadResult.Unchanged, null, parent,
                    interactive ? snapshot.FileName : null, interactive ? true : null, ct);
            case CommitVersionResult.Superseded:
                return await CommitAsync(id, token, snapshot, UploadResult.Superseded, null, parent,
                    interactive ? snapshot.FileName : null, interactive ? false : null, ct);
            case CommitVersionResult.BlobUnavailable: return await PendingRetryAsync(id, token, UploadFailureCodes.BlobUnavailable, ct);
            case CommitVersionResult.Busy: return await PendingRetryAsync(id, token, UploadFailureCodes.StorageBusy, ct);
            case CommitVersionResult.QuotaExceeded: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.QuotaExceeded, ct);
            case CommitVersionResult.NameConflict: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.NameConflict, ct);
            case CommitVersionResult.NodeInTrash: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.NodeInTrash, ct);
            case CommitVersionResult.Denied: return await FailAsync(id, token, snapshot, caller, UploadFailureCodes.Denied, ct);
            case CommitVersionResult.Invalid invalid: return await FailAsync(id, token, snapshot, caller, invalid.Code, ct);
            default: return await FailAsync(id, token, snapshot, caller, "invalid_request", ct);
        }
    }

    // ---- registration: each one is a short transaction conditional on the token -----------------------------------

    private async Task<bool> RegisterAsync(UploadId id, Func<Upload, DateTimeOffset, Transition> transition, CancellationToken ct) =>
        await unitOfWork.ExecuteAsync(async c =>
        {
            var upload = await uploads.LockAsync(id, c);
            if (upload is null || transition(upload, time.GetUtcNow()) == Transition.Rejected) return false;
            await uploads.UpdateAsync(upload, c);
            return true;
        }, ct);

    private Task<TusOutcome<FinalizedUpload>> CommittedAsync(UploadId id, FinalizeToken token, Upload snapshot, CommitVersionResult.Created c, CancellationToken ct)
    {
        var interactive = snapshot.Kind == UploadKind.Interactive;
        return CommitAsync(id, token, snapshot, UploadResult.Created, c.VersionId, c.NodeId,
            interactive ? c.FinalName ?? snapshot.FileName : null, interactive ? c.IsCurrent : null, ct);
    }

    private async Task<TusOutcome<FinalizedUpload>> CommitAsync(UploadId id, FinalizeToken token, Upload snapshot, UploadResult result, Guid? versionId, Guid node,
        string? finalName, bool? isCurrent, CancellationToken ct)
    {
        if (!await RegisterAsync(id, (u, now) => u.Commit(token, result, versionId, new NodeId(node), now, preCommitCheckPassed: true, finalName, isCurrent), ct))
            return Fail(TusErrorCodes.UploadFinalizing, 202);
        await DeleteStagingAsync(snapshot.StagingKey!.Value.Value, ct);
        await events.PublishAsync(new UploadCommitted(snapshot.Id.Value, snapshot.CorrelationId.Value, snapshot.GrantKey, Wire(result), versionId, node, snapshot.Size, EventKind(snapshot)), ct);
        return TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload(Wire(result), versionId, node));
    }

    private async Task<TusOutcome<FinalizedUpload>> FailAsync(UploadId id, FinalizeToken token, Upload snapshot, TusCaller caller, string code, CancellationToken ct)
    {
        if (!await RegisterAsync(id, (u, now) => u.Fail(token, code, now), ct)) return Fail(TusErrorCodes.UploadFinalizing, 202);
        await DeleteStagingAsync(snapshot.StagingKey!.Value.Value, ct);
        await events.PublishAsync(new UploadFailed(snapshot.Id.Value, snapshot.CorrelationId.Value, snapshot.GrantKey, code, EventKind(snapshot)), ct);
        await AuditAsync(IngestAuditActions.Failed, snapshot, caller, code, ct);
        return FailureOf(code);
    }

    private async Task<TusOutcome<FinalizedUpload>> HashMismatchAsync(UploadId id, FinalizeToken token, Upload snapshot, TusCaller caller, CancellationToken ct)
    {
        if (!await RegisterAsync(id, (u, now) => u.MarkHashMismatch(token, now), ct)) return Fail(TusErrorCodes.UploadFinalizing, 202);
        await DeleteStagingAsync(snapshot.StagingKey!.Value.Value, ct);
        await events.PublishAsync(new UploadFailed(snapshot.Id.Value, snapshot.CorrelationId.Value, snapshot.GrantKey, UploadFailureCodes.HashMismatch, EventKind(snapshot)), ct);
        await AuditAsync(IngestAuditActions.HashMismatch, snapshot, caller, UploadFailureCodes.HashMismatch, ct);
        return Fail(TusErrorCodes.HashMismatch, 460);
    }

    private async Task<TusOutcome<FinalizedUpload>> PendingRetryAsync(UploadId id, FinalizeToken token, string code, CancellationToken ct)
    {
        if (!await RegisterAsync(id, (u, now) => u.MarkPendingRetry(token, code, now), ct)) return Fail(TusErrorCodes.UploadFinalizing, 202);
        return TusOutcome<FinalizedUpload>.Fail(new TusFailure(code, 503, RetryAfterSeconds: PendingRetryAfterSeconds));
    }

    private Task AuditAsync(string action, Upload snapshot, TusCaller caller, string code, CancellationToken ct) =>
        audit.RecordAsync(new AuditRecord(time.GetUtcNow(), UploadAccess.Principal(caller), action, AuditOutcome.Failed, null, null,
            new Dictionary<string, string> { ["failure"] = code, ["uploadId"] = snapshot.Id.Value, ["size"] = snapshot.Size.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            caller.SourceAddress), ct);

    private static IngestUploadKind EventKind(Upload u) => u.Kind == UploadKind.Interactive ? IngestUploadKind.Interactive : IngestUploadKind.Backup;

    private static NamePolicy PolicyOf(InteractiveNamePolicy? policy) => policy switch
    {
        InteractiveNamePolicy.FailIfExists => NamePolicy.FailIfExists,
        InteractiveNamePolicy.CreateWithSuffix => NamePolicy.CreateWithSuffix,
        _ => NamePolicy.AddVersion,
    };

    private async Task DeleteStagingAsync(string key, CancellationToken ct)
    {
        try { await staging.DeleteAsync(key, ct); }
        catch (StagingNotFoundException) { }
    }

    // ---- lease and reservation ------------------------------------------------------------------------------------

    private async Task RenewLoopAsync(UploadId id, FinalizeToken token, Upload snapshot, IngestSettingsSnapshot s, CancellationToken stop)
    {
        var period = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, s.FinalizeLease.Ticks / 5));
        using var timer = new PeriodicTimer(period, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    var renewed = await RegisterAsync(id, (u, now) => u.RenewLease(token, now, s.FinalizeLease), stop);
                    if (!renewed) return;
                    await ExtendReservationAsync(snapshot, s, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception) { /* a failed renewal is retried on the next tick; the lease expiry (0124) covers the rest */ }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Backup.md 6.12 (single rule): see <see cref="ReservationExtensionTracker"/>.</summary>
    private async Task ExtendReservationAsync(Upload snapshot, IngestSettingsSnapshot s, CancellationToken ct)
    {
        if (snapshot.QuotaReservationId is not { } reservation) return;
        var now = time.GetUtcNow();
        if (!extensions.TryClaim(snapshot.CorrelationId.Value, now, s.ReservationHorizon, s.ReservationExtendInterval)) return;
        await storage.ExtendQuotaReservationAsync(reservation.Value, now + s.ReservationHorizon, ct);
    }

    // ---- wire -----------------------------------------------------------------------------------------------------

    private static string Wire(UploadResult result) => result switch
    {
        UploadResult.Unchanged => "unchanged",
        UploadResult.Superseded => "superseded",
        _ => "created",
    };

    private static TusOutcome<FinalizedUpload> Fail(string code, int status) => TusOutcome<FinalizedUpload>.Fail(new TusFailure(code, status));

    private static TusOutcome<FinalizedUpload> FailureOf(string code) => code switch
    {
        UploadFailureCodes.HashMismatch => Fail(TusErrorCodes.HashMismatch, 460),
        UploadFailureCodes.QuotaExceeded => Fail(TusErrorCodes.QuotaExceeded, 507),
        UploadFailureCodes.NameConflict => Fail(TusErrorCodes.NameConflict, 409),
        UploadFailureCodes.NodeInTrash => Fail(TusErrorCodes.NodeInTrash, 409),
        UploadFailureCodes.Denied => Fail(TusErrorCodes.NodeActionDenied, 403),
        UploadFailureCodes.SizeMismatch => Fail(TusErrorCodes.UploadLengthMismatch, 400),
        UploadFailureCodes.DeviceNotActive => Fail(TusErrorCodes.UploadGone, 410),
        _ => Fail(code, 422),
    };
}
