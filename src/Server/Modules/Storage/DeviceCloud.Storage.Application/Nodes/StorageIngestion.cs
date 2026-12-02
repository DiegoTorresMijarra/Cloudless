using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// <see cref="IStorageIngestion"/> (storage.md 3.3). <c>EnsureFolderPathAsync</c> resolves the path one segment at a time, each in its own short
/// transaction that holds a single node lock (<c>FOR SHARE</c> on the parent), so it can never cross with a subtree operation that locks by
/// <c>Id</c> (storage.md 6.14, N2). A folder created before a later segment fails stays: the call is idempotent and the retry continues.
/// </summary>
public sealed class StorageIngestion(
    INodeRepository nodes,
    NodeUseCases useCases,
    NodeTrash trash,
    NodeAccessGuard guard,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IBlobStore blobStore,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time) : IStorageIngestion
{
    private const int MaxLookups = 3;
    private const string InvalidHash = "invalid_hash";
    private const string InvalidSize = "invalid_size";
    private const string SizeMismatch = "size_mismatch";

    // ---- blobs ---------------------------------------------------------------------------------------------------------------

    public async Task<bool> IsBlobAvailableAsync(string sha256, CancellationToken ct) =>
        BlobHash.TryParse(sha256, out var hash) && (await blobs.GetAsync(hash, ct))?.State == BlobState.Present;

    public async Task<BlobStoreResult> StoreBlobAsync(string sha256, Stream content, long size, CancellationToken ct)
    {
        if (!BlobHash.TryParse(sha256, out var hash))
            throw new ArgumentException("A SHA-256 is 64 lowercase hexadecimal characters.", nameof(sha256));
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentNullException.ThrowIfNull(content);
        // An empty content reads nothing, so the stream could not verify it: compare with the SHA-256 of nothing before reserving anything.
        if (size == 0 && !CryptographicOperations.FixedTimeEquals(SHA256.HashData([]), Convert.FromHexString(hash.Value)))
            return BlobStoreResult.HashMismatch;
        try
        {
            // 1. Reserve before the PUT, in its own short transaction (the row is not held during the upload).
            var reservation = await unitOfWork.ExecuteAsync(token => blobs.ReserveAsync(hash, size, time.GetUtcNow(), token), ct);
            if (reservation == BlobReservation.AlreadyPresent) return BlobStoreResult.AlreadyPresent;
            if (reservation == BlobReservation.Unavailable) return BlobStoreResult.Unavailable;

            // 2. The PUT (idempotent). The content is verified while it is read, so a wrong content never completes an object.
            using var verifying = new HashVerifyingStream(content, Convert.FromHexString(hash.Value), size);
            try
            {
                await blobStore.PutAsync(hash, verifying, size, ct);
            }
            catch (Exception) when (verifying.Mismatched)
            {
                // The Pending reservation stays: the garbage collector expires it (0063). It never becomes Present.
                return BlobStoreResult.HashMismatch;
            }

            // The engine returned without reading everything: only acceptable if it read nothing because the object already exists (it
            // was verified when it was stored). A partial read that never reached the end proves nothing.
            if (!verifying.Verified && verifying.BytesRead > 0)
                return BlobStoreResult.HashMismatch;

            // 3. Confirm, writing the verified size. Never inserts: no row or Deleting means the collector got there first.
            var verifiedSize = verifying.Verified ? size : (long?)null;
            var confirmation = await unitOfWork.ExecuteAsync(token => blobs.ConfirmAsync(hash, time.GetUtcNow(), token, verifiedSize), ct);
            return confirmation == BlobConfirmation.Confirmed ? BlobStoreResult.Stored : BlobStoreResult.Unavailable;
        }
        catch (StorageBusyException)
        {
            return BlobStoreResult.Busy;
        }
    }

    public async Task<string?> GetCurrentHashAsync(Guid parentNodeId, string name, CancellationToken ct)
    {
        if (!NodeName.TryCreate(name, out var parsed)) return null;
        var child = await nodes.FindActiveChildAsync(new NodeId(parentNodeId), parsed.NormalizedName, ct);
        if (child is not { Kind: NodeKind.File }) return null;
        return (await versions.GetCurrentAsync(child.Id, ct))?.BlobHash.Value;
    }

    // ---- versions ------------------------------------------------------------------------------------------------------------

    /// <summary>A non-<c>Created</c> outcome that must undo the whole transaction (the File that was about to be created included).</summary>
    private sealed class CommitAborted(CommitVersionResult result, QuotaRejection? rejection = null) : Exception
    {
        public CommitVersionResult Result { get; } = result;

        /// <summary>Set when a quota rejected the Version: its audit and its 100 % warning happen after the rollback.</summary>
        public QuotaRejection? Rejection { get; } = rejection;
    }

    private sealed record QuotaRejection(UsageScope Scope, long UsedBytes, long QuotaBytes, long Size);

    /// <summary>The File or the name changed between the lookup and the lock (or the insert lost the race): back to the savepoint and look again.</summary>
    private sealed class LookupChanged : Exception;

    private sealed record Committed(Node File, bool FileCreated, FileVersion Stored, FileVersion? Replaced, IReadOnlyList<Guid> AncestorIds,
        IReadOnlyList<QuotaThresholdReached> Warnings);

    public async Task<CommitVersionResult> CommitVersionAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct)
    {
        if (!BlobHash.TryParse(request.Sha256, out var hash)) return new CommitVersionResult.Invalid(InvalidHash);
        if (request.Size < 0) return new CommitVersionResult.Invalid(InvalidSize);
        if (!NodeName.TryCreate(request.Name, out var name)) return new CommitVersionResult.Invalid(StorageErrorCodes.InvalidName);

        var parentId = new NodeId(request.ParentNodeId);
        var parent = await nodes.GetAsync(parentId, ct);
        if (parent is null) return new CommitVersionResult.Invalid(NodeErrorCodes.NodeNotFound);
        if (parent.Kind == NodeKind.File) return new CommitVersionResult.Invalid(StorageErrorCodes.ParentNotFolder);
        // Write on the parent, before the transaction (a denial must not hold locks). A parent in the trash is decided under the lock.
        if (!(await guard.RequireAsync(principal, NodeActions.Write, parentId.Value, null, ct)).IsAllowed)
            return new CommitVersionResult.Denied();

        var by = new PrincipalRef(Enum.Parse<DomainPrincipalType>(principal.Type.ToString()), principal.PrincipalId, new UserId(principal.UserId));
        DeviceId? device = request.DeviceId is { } d ? new DeviceId(d) : null;
        Committed committed;
        try
        {
            committed = await unitOfWork.ExecuteAsync(token => CommitCoreAsync(parentId, name, hash, request.Size, request.SourceMTime, by, device, token), ct);
        }
        catch (CommitAborted aborted)
        {
            if (aborted.Rejection is { } rejection)
                await ReportRejectionAsync(principal, rejection, ct);
            return aborted.Result;
        }
        catch (StorageBusyException)
        {
            return new CommitVersionResult.Busy();
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NodeInTrash)
        {
            return new CommitVersionResult.NodeInTrash();
        }
        catch (StorageDomainException e)
        {
            return new CommitVersionResult.Invalid(e.Code);
        }

        await PublishAsync(principal, committed, ct);
        return new CommitVersionResult.Created(committed.Stored.Id.Value, committed.File.Id.Value, committed.Stored.IsCurrent);
    }

    /// <summary>Inside the transaction. The lookup of the File is repeated, at most <see cref="MaxLookups"/> times, from a savepoint taken before the locks.</summary>
    private async Task<Committed> CommitCoreAsync(NodeId parentId, NodeName name, BlobHash hash, long size, DateTimeOffset sourceMTime,
        PrincipalRef by, DeviceId? device, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.WithSavepointAsync(token => TryCommitAsync(parentId, name, hash, size, sourceMTime, by, device, token), ct);
            }
            catch (LookupChanged) when (attempt < MaxLookups)
            {
                // Look again from the start: the savepoint released the locks.
            }
            catch (LookupChanged e)
            {
                throw new StorageBusyException($"The File '{name.Value}' kept changing while its Version was committed.", e);
            }
        }
    }

    private async Task<Committed> TryCommitAsync(NodeId parentId, NodeName name, BlobHash hash, long size, DateTimeOffset sourceMTime,
        PrincipalRef by, DeviceId? device, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        // 1. Nodes (global order, storage.md 6.4): a lookup without locks, then the parent FOR SHARE and the File FOR UPDATE in Id order.
        var found = await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct);
        if (found is { Kind: not NodeKind.File })
            throw new CommitAborted(new CommitVersionResult.NameConflict());
        var requests = new List<NodeLockRequest> { new(parentId, NodeLockMode.Share) };
        if (found is not null)
            requests.Add(new NodeLockRequest(found.Id, NodeLockMode.Update));
        var locked = await nodes.LockNodesInOrderAsync(requests, ct);

        // Revalidation under the locks.
        var parent = locked.FirstOrDefault(n => n.Id == parentId) ?? throw new CommitAborted(new CommitVersionResult.Invalid(NodeErrorCodes.NodeNotFound));
        if (parent.State != NodeState.Active)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);

        Node file;
        var fileCreated = found is null;
        if (found is not null)
        {
            file = locked.FirstOrDefault(n => n.Id == found.Id) ?? throw new LookupChanged();
            if (file.State != NodeState.Active || file.Kind != NodeKind.File || file.ParentId != parentId || file.Name.NormalizedName != name.NormalizedName)
                throw new LookupChanged();
        }
        else
        {
            // 2. A File that does not exist is created under the savepoint. Losing the race for the name is not a NameConflict: look again.
            var ancestors = (await nodes.GetAncestorsAsync(parentId, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
            file = Node.CreateChild(NodeId.New(), NodeKind.File, name, parent, ancestors, settings.Current.MaxNodeDepth, null, now);
            try
            {
                await nodes.AddAsync(file, ct);
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NameConflict)
            {
                throw new LookupChanged();
            }
        }

        // 3. Decide with the Versions of the File (they cannot change: the File is locked) and the effective policy.
        var existing = fileCreated ? [] : await versions.ListAsync(file.Id, ct);
        var policy = await overrides.FindNearestAsync(file.Id, ct)
                     ?? (await spaces.GetAsync(file.SpaceId, ct))?.Versioning
                     ?? VersioningPolicy.Default;
        var incoming = new FileVersion(FileVersionId.New(), file.Id, hash, size, sourceMTime, now, by, device);
        var admission = VersionHistory.Admit(existing, incoming, policy.Enabled, now);

        // 4. Blobs in hash order (the new one and, with a replacement, the old one).
        var hashes = new List<BlobHash> { hash };
        if (admission.Replaced is { } replacedVersion)
            hashes.Add(replacedVersion.BlobHash);
        var lockedBlobs = await blobs.LockManyAsync(hashes, ct);
        var blob = lockedBlobs.FirstOrDefault(b => b.Hash == hash);
        if (blob is not { State: BlobState.Present })
            throw new CommitAborted(new CommitVersionResult.BlobUnavailable());
        if (blob.Size != size)
            throw new CommitAborted(new CommitVersionResult.Invalid(SizeMismatch));

        switch (admission.Outcome)
        {
            case VersionOutcome.Unchanged:
                throw new CommitAborted(new CommitVersionResult.Unchanged());
            case VersionOutcome.Superseded:
                throw new CommitAborted(new CommitVersionResult.Superseded());
        }
        var stored = admission.Stored!;

        // 5. Counters (Space before users, by Id): the net delta of storage.md 2.6, against the quota of each scope.
        var warnings = await ApplyUsageAsync(file.SpaceId, UsagePlan.ForAdmission(stored, admission.Replaced), size, ct);

        // 6. The Version. The old current one stops being current (or goes) before the new one is inserted: there is one current per File.
        foreach (var demoted in admission.Demoted)
            await versions.UpdateAsync(demoted, ct);
        if (admission.Replaced is { } replaced)
        {
            await versions.DeleteAsync(replaced.Id, ct);
            await blobs.RemoveReferenceAsync(replaced.BlobHash, ct);
        }
        await versions.AddAsync(stored, ct);
        await blobs.AddReferenceAsync(hash, ct);

        IReadOnlyList<Guid> ancestorIds = admission.Replaced is null
            ? []
            : (await nodes.GetAncestorsAsync(file.Id, ct)).Where(a => a.Depth > 0).OrderBy(a => a.Depth).Select(a => a.Node.Id.Value).ToList();
        return new Committed(file, fileCreated, stored, admission.Replaced, ancestorIds, warnings);
    }

    /// <summary>
    /// Applies the net change to the counters, Space first and then users by Id (the global order of storage.md 6.4), each against its
    /// quota in one conditional UPDATE. The first counter that does not fit aborts the whole transaction (the ones already charged are
    /// undone) with <c>QuotaExceeded</c>. Returns the 80 % and 100 % warnings crossed, to publish after the commit.
    /// </summary>
    private async Task<IReadOnlyList<QuotaThresholdReached>> ApplyUsageAsync(SpaceId spaceId, UsagePlan plan, long size, CancellationToken ct)
    {
        var warnings = new List<QuotaThresholdReached>();
        if (plan.SpaceDeltaBytes != 0)
        {
            var quota = (await spaces.GetAsync(spaceId, ct))?.QuotaBytes;
            await ChargeAsync(UsageScope.ForSpace(spaceId), plan.SpaceDeltaBytes, quota, size, warnings, ct);
        }
        foreach (var delta in plan.UserDeltas.Where(u => u.DeltaBytes != 0).OrderBy(u => u.UserId.Value.ToString("D"), StringComparer.Ordinal))
        {
            var quota = (await userQuotas.GetAsync(delta.UserId, ct))?.QuotaBytes;
            await ChargeAsync(UsageScope.ForUser(delta.UserId), delta.DeltaBytes, quota, size, warnings, ct);
        }
        return warnings;
    }

    private async Task ChargeAsync(UsageScope scope, long delta, long? quota, long size, List<QuotaThresholdReached> warnings, CancellationToken ct)
    {
        var change = await counters.TryAddAsync(scope, delta, quota, ct);
        if (change.Exceeded)
            throw new CommitAborted(new CommitVersionResult.QuotaExceeded(ScopeName(scope)), new QuotaRejection(scope, change.BeforeBytes, quota ?? 0, size));
        if (quota is not { } limit)
            return;
        var warned = (await counters.GetAsync(scope, ct)).WarnedThreshold;
        var evaluation = new UsageCounter(change.BeforeBytes, limit, warned).Evaluate(delta);
        if (evaluation.NewWarnedThreshold != warned)
            await counters.SetWarnedAsync(scope, evaluation.NewWarnedThreshold, ct);
        if (evaluation.ThresholdReached is { } percent)
            warnings.Add(new QuotaThresholdReached(ScopeName(scope), scope.Id, percent, change.AfterBytes, limit));
    }

    private static string ScopeName(UsageScope scope) => scope.Type == QuotaScope.Space ? "space" : "user";

    /// <summary>
    /// After the rollback: audits the rejection and stores the 100 % warning in its own transaction with a conditional update, so only the
    /// first rejection (or the one that did not find the counter warned) publishes it, even with concurrent rejections (storage.md 2.6).
    /// </summary>
    private async Task ReportRejectionAsync(CurrentPrincipal principal, QuotaRejection rejection, CancellationToken ct)
    {
        var scope = ScopeName(rejection.Scope);
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.QuotaExceeded,
                AuditOutcome.Denied, null, rejection.Scope.Id, new Dictionary<string, string>
                {
                    ["scope"] = scope,
                    ["usedBytes"] = rejection.UsedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["quotaBytes"] = rejection.QuotaBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["size"] = rejection.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }, null), ct);
            var first = await unitOfWork.ExecuteAsync(token => counters.SetWarnedAsync(rejection.Scope, UsageCounter.FullPercent, token), ct);
            if (first)
                await events.PublishAsync(new QuotaThresholdReached(scope, rejection.Scope.Id, UsageCounter.FullPercent, rejection.UsedBytes, rejection.QuotaBytes), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The Version was already refused and undone: whatever fails here (the audit, the transaction of the warning, a subscriber) must
            // not turn the answer into an error. The next rejection stores the warning again. The failure is left in the audit, best effort.
            await TryRecordWarningFailureAsync(rejection, scope, e);
        }
    }

    private async Task TryRecordWarningFailureAsync(QuotaRejection rejection, string scope, Exception error)
    {
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.QuotaWarningFailed, AuditOutcome.Failed,
                null, rejection.Scope.Id, new Dictionary<string, string> { ["scope"] = scope, ["error"] = error.GetType().Name }, null), CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing else can report it.
        }
    }

    private async Task PublishAsync(CurrentPrincipal principal, Committed committed, CancellationToken ct)
    {
        var (file, created, stored, replaced, ancestorIds, warnings) = committed;
        var parentId = file.ParentId!.Value.Value;
        var details = new Dictionary<string, string>
        {
            ["name"] = file.Name.Value,
            ["spaceId"] = file.SpaceId.Value.ToString(),
            ["parentId"] = parentId.ToString(),
            ["blobHash"] = stored.BlobHash.Value,
            ["size"] = stored.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["isCurrent"] = stored.IsCurrent ? "true" : "false",
            ["fileCreated"] = created ? "true" : "false",
        };
        if (stored.DeviceId is { } device)
            details["deviceId"] = device.Value.ToString();
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.VersionCreated,
            AuditOutcome.Succeeded, file.Id.Value, stored.Id.Value, details, null), ct);

        if (created)
            await events.PublishAsync(new NodeCreated(file.Id.Value, file.SpaceId.Value, parentId, "file"), ct);
        await events.PublishAsync(new FileVersionCreated(stored.Id.Value, file.Id.Value, file.SpaceId.Value, stored.BlobHash.Value, stored.Size,
            stored.IsCurrent, stored.UploadedByUserId.Value), ct);
        if (replaced is not null)
            await events.PublishAsync(new FileVersionPurged(replaced.Id.Value, file.Id.Value, file.SpaceId.Value, replaced.BlobHash.Value,
                FilePurgeReason.Replaced, ancestorIds, file.Name.Value, replaced.IsCurrent), ct);
        foreach (var warning in warnings)
            await events.PublishAsync(warning, ct);
    }

    // ---- trash ----------------------------------------------------------------------------------------------------------------

    public async Task<TrashResult> TrashAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        try
        {
            var trashed = await trash.TrashAsync(principal, nodeId, null, ct);
            return new TrashResult.Trashed(trashed.TrashRootId, trashed.NodeCount);
        }
        catch (StorageBusyException)
        {
            return new TrashResult.Busy();
        }
        catch (NodeException e) when (e.Code == StorageAuthorizationErrorCodes.NodeActionDenied)
        {
            return new TrashResult.Denied();
        }
        catch (NodeException e) when (e.Code == NodeErrorCodes.NodeNotFound)
        {
            return new TrashResult.NotFound();
        }
        catch (NodeException e) when (e.Code == StorageErrorCodes.NodeInTrash)
        {
            return new TrashResult.NodeInTrash();
        }
        catch (NodeException e) when (e.Code == StorageErrorCodes.RootNodeImmutable)
        {
            return new TrashResult.RootNodeImmutable();
        }
    }

    // ---- folders -------------------------------------------------------------------------------------------------------------

    public async Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct)
    {
        try
        {
            var names = new List<NodeName>();
            foreach (var segment in (relativePath ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!NodeName.TryCreate(segment, out var name))
                    return new FolderResult.Invalid(StorageErrorCodes.InvalidName);
                names.Add(name);
            }

            var current = await nodes.GetAsync(new NodeId(baseNodeId), ct);
            if (current is null)
                return new FolderResult.Invalid(NodeErrorCodes.NodeNotFound);
            if (current.Kind == NodeKind.File)
                return new FolderResult.Invalid(StorageErrorCodes.ParentNotFolder);
            if (current.State != NodeState.Active)
                return new FolderResult.NodeInTrash();
            // Writing on the base is needed only if something is created; each created segment is authorized on its own parent (below).
            foreach (var name in names)
            {
                var child = await FindOrCreateAsync(principal, current.Id, name, ct);
                if (child.Kind == NodeKind.File)
                    return new FolderResult.NameConflict();
                current = child;
            }
            return new FolderResult.Ok(current.Id.Value);
        }
        catch (DeniedException)
        {
            return new FolderResult.Denied();
        }
        catch (StorageBusyException)
        {
            return new FolderResult.Busy();
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NodeInTrash)
        {
            return new FolderResult.NodeInTrash();
        }
        catch (StorageDomainException e)
        {
            return new FolderResult.Invalid(e.Code);
        }
        catch (NodeException e)
        {
            return new FolderResult.Invalid(e.Code);
        }
    }

    private sealed class DeniedException : Exception;

    private async Task<Node> FindOrCreateAsync(CurrentPrincipal principal, NodeId parentId, NodeName name, CancellationToken ct)
    {
        if (await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) is { } existing)
            return existing;
        // Write on the parent of every folder we create (an E3 deny on an intermediate folder must hold); existing segments need nothing.
        if (!(await guard.RequireAsync(principal, NodeActions.Write, parentId.Value, null, ct)).IsAllowed)
            throw new DeniedException();
        try
        {
            return await useCases.CreateChildFolderAsync(principal, parentId, name, null, ct);
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NameConflict)
        {
            // Another writer created the same segment between the lookup and the insert: use theirs.
            return await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) ?? throw new StorageBusyException("The folder vanished while being created.", e);
        }
    }
}
