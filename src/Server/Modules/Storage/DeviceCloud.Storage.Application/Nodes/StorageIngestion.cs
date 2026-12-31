using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// <see cref="IStorageIngestion"/> (storage.md 3.3). <c>EnsureFolderPathAsync</c> resolves the path one segment at a time, each in its own short
/// transaction that holds a single node lock (<c>FOR SHARE</c> on the parent), so it can never cross with a subtree operation that locks by
/// <c>Id</c> (storage.md 6.14, N2). A folder created before a later segment fails stays: the call is idempotent and the retry continues.
/// </summary>
public sealed partial class StorageIngestion(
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
    IQuotaReservationRepository reservations,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    IAuditLog audit,
    IStorageEventPublisher events,
    IIngestionReads reads,
    TimeProvider time) : IStorageIngestion
{
    private readonly VersionWriter writer = new(nodes, spaces, versions, overrides, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    private readonly QuotaReservationUseCases reservationUseCases = new(spaces, counters, userQuotas, reservations, unitOfWork, time);

    private const int MaxLookups = 3;

    /// <summary>The last suffix <c>CreateWithSuffix</c> tries.</summary>
    private const int MaxSuffixAttempts = 1000;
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

    // ---- quota reservations (0101) -------------------------------------------------------------------------------------------

    public Task<QuotaReservationResult> ReserveQuotaAsync(QuotaReservationRequest request, CancellationToken ct) => reservationUseCases.ReserveAsync(request, ct);

    public Task<QuotaReservationExtendResult> ExtendQuotaReservationAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct) => reservationUseCases.ExtendAsync(reservationId, expiresAt, ct);

    public Task<long> ReleaseQuotaReservationAsync(string holderKind, Guid holderId, string reason, CancellationToken ct) =>
        reservationUseCases.ReleaseAsync(holderKind, holderId, reason, ct);

    public IAsyncEnumerable<QuotaReservationInfo> ListActiveQuotaReservationsAsync(string holderKind, DateTimeOffset createdBefore, CancellationToken ct) =>
        reservationUseCases.ListActiveAsync(holderKind, createdBefore, ct);

    // ---- versions ------------------------------------------------------------------------------------------------------------

    /// <summary>A non-<c>Created</c> outcome that must undo the whole transaction (the File that was about to be created included).</summary>
    private sealed class CommitAborted(CommitVersionResult result, QuotaRejection? rejection = null) : Exception
    {
        public CommitVersionResult Result { get; } = result;

        /// <summary>Set when a quota rejected the Version: its audit and its 100 % warning happen after the rollback.</summary>
        public QuotaRejection? Rejection { get; } = rejection;
    }

    /// <summary>The File or the name changed between the lookup and the lock (or the insert lost the race): back to the savepoint and look again.</summary>
    private sealed class LookupChanged : Exception;

    private sealed record Commit(CurrentPrincipal Principal, DecisionBasis? ParentBasis, NodeId ParentId, NodeName Name, BlobHash Hash, long Size,
        DateTimeOffset SourceMTime, PrincipalRef By, DeviceId? Device, Guid? ReservationId, long Share, NamePolicy NamePolicy, bool MakeCurrent,
        string? IdempotencyKey)
    {
        public Action<LockedCommit>? Check { get; init; }
    }

    private sealed record Committed(Node File, bool FileCreated, FileVersion Stored, FileVersion? Replaced, WrittenVersion Written);

    public async Task<CommitVersionResult.Created?> FindCommittedVersionAsync(string idempotencyKey, bool makeCurrent, CancellationToken ct) =>
        await versions.FindByIdempotencyKeyAsync(idempotencyKey, ct) is { } v
            // A commit that asked for MakeCurrent always created the current Version, whatever happened to it afterwards.
            ? new CommitVersionResult.Created(v.VersionId.Value, v.NodeId.Value, makeCurrent || v.IsCurrent, v.FileName)
            : null;

    public Task<CommitVersionResult> CommitVersionAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct) =>
        CommitGuardedAsync(principal, request, null, ct);

    /// <summary><see cref="CommitVersionAsync"/> with a last check under the locks: what it throws rolls the commit back and reaches the caller.</summary>
    private async Task<CommitVersionResult> CommitGuardedAsync(CurrentPrincipal principal, CommitVersionRequest request, Action<LockedCommit>? check,
        CancellationToken ct)
    {
        // A repeated commit answers what the first one did, before any check of the present state (ingest.md I2).
        if (request.IdempotencyKey is { } key && await FindCommittedVersionAsync(key, request.MakeCurrent, ct) is { } repeated)
            return repeated;
        if (!BlobHash.TryParse(request.Sha256, out var hash)) return new CommitVersionResult.Invalid(InvalidHash);
        if (request.Size < 0) return new CommitVersionResult.Invalid(InvalidSize);
        if (!NodeName.TryCreate(request.Name, out var name)) return new CommitVersionResult.Invalid(StorageErrorCodes.InvalidName);

        var parentId = new NodeId(request.ParentNodeId);
        var parent = await nodes.GetAsync(parentId, ct);
        if (parent is null) return new CommitVersionResult.Invalid(NodeErrorCodes.NodeNotFound);
        if (parent.Kind == NodeKind.File) return new CommitVersionResult.Invalid(StorageErrorCodes.ParentNotFolder);
        // Write on the parent, before the transaction (a denial must not hold locks). A parent in the trash is decided under the lock.
        NodeAccessResult access;
        try
        {
            access = await guard.RequireAsync(principal, NodeActions.Write, parentId.Value, null, ct);
            if (!access.IsAllowed)
                return new CommitVersionResult.Denied();
        }
        catch (AuthorizationBusyException)
        {
            return new CommitVersionResult.Busy();
        }

        var commit = new Commit(principal, access.Basis, parentId, name, hash, request.Size, request.SourceMTime,
            NodeAccessGuard.ToPrincipalRef(principal), request.DeviceId is { } d ? new DeviceId(d) : null,
            request.QuotaReservationId, request.ReservedShareBytes, request.NamePolicy, request.MakeCurrent, request.IdempotencyKey) { Check = check };
        Committed committed;
        try
        {
            committed = await unitOfWork.ExecuteAsync(token => CommitCoreAsync(commit, token), ct);
        }
        catch (CommitAborted aborted)
        {
            if (aborted.Rejection is { } rejection)
                await writer.ReportRejectionAsync(principal, rejection, ct);
            return aborted.Result;
        }
        catch (Exception e) when (e is StorageBusyException or AuthorizationBusyException)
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

        await PublishAsync(principal, committed, CancellationToken.None);
        return new CommitVersionResult.Created(committed.Stored.Id.Value, committed.File.Id.Value, committed.Stored.IsCurrent, committed.File.Name.Value);
    }

    /// <summary>Inside the transaction. The lookup of the File is repeated, at most <see cref="MaxLookups"/> times, from a savepoint taken before the locks.</summary>
    private async Task<Committed> CommitCoreAsync(Commit commit, CancellationToken ct)
    {
        if (commit.IdempotencyKey is { } key)
        {
            // Outside the savepoints, so a retry of the lookup keeps the lock. Another commit of this key has either ended or waits here.
            await versions.LockIdempotencyKeyAsync(key, ct);
            if (await FindCommittedVersionAsync(key, commit.MakeCurrent, ct) is { } repeated)
                throw new CommitAborted(repeated);
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.WithSavepointAsync(token => TryCommitAsync(commit, token), ct);
            }
            catch (LookupChanged) when (attempt < MaxLookups)
            {
                // Look again from the start: the savepoint released the locks.
            }
            catch (LookupChanged e)
            {
                throw new StorageBusyException($"The File '{commit.Name.Value}' kept changing while its Version was committed.", e);
            }
        }
    }

    private async Task<Committed> TryCommitAsync(Commit commit, CancellationToken ct)
    {
        var (principal, parentBasis, parentId, name, hash, size, sourceMTime, by, device, reservationId, share, namePolicy, makeCurrent, idempotencyKey) = commit;
        var now = time.GetUtcNow();

        // 1. Nodes (global order, storage.md 6.4): a lookup without locks, then the parent FOR SHARE and the File FOR UPDATE in Id order.
        // Only AddVersion reuses a File, so only it has to lock one: the other policies look at the names once the parent is locked.
        var found = namePolicy == NamePolicy.AddVersion ? await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) : null;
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
            // A deny on the File itself (authorization.md 7.10): evaluated on the locked row, before anything is written.
            if (!NodeAccessGuard.CoversAncestors(parentBasis)
                && !(await guard.RequireAsync(principal, NodeActions.Write, file.Id.Value, null, ct)).IsAllowed)
                throw new CommitAborted(new CommitVersionResult.Denied());
        }
        else if (namePolicy == NamePolicy.CreateWithSuffix)
        {
            file = await CreateWithFreeNameAsync(parent, name, now, ct);
        }
        else
        {
            if (namePolicy == NamePolicy.FailIfExists
                && await nodes.FindActiveChildAsync(parentId, name.NormalizedName, ct) is { } taken)
                throw new CommitAborted(new CommitVersionResult.NameConflict(taken.Kind.ToString()));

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
        var policy = await writer.EffectivePolicyAsync(file, ct);
        var incoming = new FileVersion(FileVersionId.New(), file.Id, hash, size, sourceMTime, now, by, device, IdempotencyKey: idempotencyKey);
        var admission = VersionHistory.Admit(existing, incoming, policy.Enabled, now, makeCurrent);
        if (commit.Check is { } check)
        {
            var chain = (await nodes.GetAncestorsAsync(parent.Id, ct)).Select(a => a.Node).ToList();
            check(new LockedCommit(file, fileCreated, chain.Any(n => n.Kind == NodeKind.DeviceRoot), existing, admission,
                VersionLoss.Of(existing, admission, policy, now)));
        }

        // 4. Blobs in hash order (the new one and, with a replacement, the old one).
        var blob = await writer.LockBlobsAsync(hash, admission.Replaced, ct);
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

        // 5 and 6. Counters (Space before users, by Id) and the Version, shared with RestoreVersion (VersionWriter).
        WrittenVersion written;
        try
        {
            var reservation = await LockReservationAsync(reservationId, share, file.SpaceId, admission, ct);
            written = await writer.WriteAsync(file, admission, reservation is null ? null : new ReservationConsumption(reservation.Value.Reservation.UserId, reservation.Value.Bytes), ct);
            if (reservation is { } held)
            {
                held.Reservation.TryConsume(held.Bytes, out _);
                await reservations.UpdateAsync(held.Reservation, ct);
            }
        }
        catch (QuotaRejectedException rejected)
        {
            throw new CommitAborted(new CommitVersionResult.QuotaExceeded(rejected.ScopeName), rejected.Rejection);
        }
        return new Committed(file, fileCreated, stored, admission.Replaced, written);
    }

    /// <summary>
    /// <c>CreateWithSuffix</c> (storage.md 12.6): the new File with the first free name of <c>name</c>, <c>name (1)</c> ... The taken names are
    /// read in one query and each attempt has its savepoint, so losing a race for a name goes on to the next one.
    /// </summary>
    private async Task<Node> CreateWithFreeNameAsync(Node parent, NodeName name, DateTimeOffset now, CancellationToken ct)
    {
        var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var candidates = new[] { name }.Concat(Enumerable.Range(1, MaxSuffixAttempts).Select(name.WithSuffix)).ToList();
        var taken = await nodes.FindActiveChildNamesAsync(parent.Id, candidates.Select(c => c.NormalizedName).ToList(), ct);
        foreach (var candidate in candidates.Where(c => !taken.Contains(c.NormalizedName)))
        {
            var file = Node.CreateChild(NodeId.New(), NodeKind.File, candidate, parent, ancestors, settings.Current.MaxNodeDepth, null, now);
            try
            {
                await unitOfWork.WithSavepointAsync(async token =>
                {
                    await nodes.AddAsync(file, token);
                    return true;
                }, ct);
                return file;
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NameConflict)
            {
                // Someone took it since the query.
            }
        }

        throw new CommitAborted(new CommitVersionResult.NameConflict());
    }

    /// <summary>
    /// The reservation a commit consumes (storage.md 6.5 step 6, Q80). It is read without a lock to know whom it belongs to; a missing one, one of another Space or user
    /// or one not active is ignored (normal admission). Otherwise the counters go first and then the reservation (6.4: level 5, then 5 bis), and it is checked again.
    /// </summary>
    private async Task<(QuotaReservation Reservation, long Bytes)?> LockReservationAsync(Guid? reservationId, long share, SpaceId spaceId, VersionAdmission admission, CancellationToken ct)
    {
        if (reservationId is not { } id || share <= 0)
            return null;
        var stored = admission.Stored!;
        bool Matches(QuotaReservation? r) => r is { IsActive: true } && r.SpaceId == spaceId && r.UserId == stored.UploadedByUserId;

        if (!Matches(await reservations.GetAsync(new QuotaReservationId(id), ct)))
            return null;
        await writer.LockCountersAsync(spaceId, UsagePlan.ForAdmission(stored, admission.Replaced), stored.UploadedByUserId, ct);
        var locked = await reservations.LockAsync(new QuotaReservationId(id), ct);
        if (!Matches(locked))
            return null;
        var bytes = Math.Min(share, locked!.RemainingBytes);
        return bytes > 0 ? (locked, bytes) : null;
    }

    private async Task PublishAsync(CurrentPrincipal principal, Committed committed, CancellationToken ct)
    {
        var (file, created, stored, replaced, written) = committed;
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
        await writer.PublishVersionEventsAsync(file, stored, replaced, written, ct);
    }

    // ---- trash ----------------------------------------------------------------------------------------------------------------

    public async Task<TrashResult> TrashAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        try
        {
            var trashed = await trash.TrashAsync(principal, nodeId, null, ct);
            return new TrashResult.Trashed(trashed.TrashRootId, trashed.NodeCount);
        }
        catch (Exception e) when (e is StorageBusyException or AuthorizationBusyException)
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
            return new TrashResult.AlreadyInTrash();
        }
        catch (NodeException e) when (e.Code == StorageErrorCodes.RootNodeImmutable)
        {
            return new TrashResult.RootNodeImmutable();
        }
    }

    // ---- path lookup, linking and scoped trash (0103) -------------------------------------------------------------------------

    /// <summary>Most paths one call resolves (issue 0103).</summary>
    public const int MaxLookupPaths = 1000;

    public async Task<IReadOnlyList<PathLookup>> GetCurrentFilesAsync(Guid baseNodeId, IReadOnlyList<string> relativePaths, CancellationToken ct)
    {
        if (relativePaths.Count > MaxLookupPaths)
            throw new ArgumentOutOfRangeException(nameof(relativePaths), $"At most {MaxLookupPaths} paths per call.");
        var result = new PathLookup[relativePaths.Count];
        Array.Fill(result, new PathLookup.Missing());
        var baseNode = await nodes.GetAsync(new NodeId(baseNodeId), ct);
        if (baseNode is null || baseNode.State != NodeState.Active)
            return result;

        // A path that is empty or has a name that cannot exist is Missing without asking; the others go in one query, without locks.
        var asked = new List<int>();
        var normalized = new List<IReadOnlyList<string>>();
        for (var i = 0; i < relativePaths.Count; i++)
        {
            var segments = new List<string>();
            var valid = true;
            foreach (var segment in (relativePaths[i] ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!NodeName.TryCreate(segment, out var name))
                {
                    valid = false;
                    break;
                }
                segments.Add(name.NormalizedName);
            }
            if (!valid || segments.Count == 0)
                continue;
            asked.Add(i);
            normalized.Add(segments);
        }
        if (asked.Count == 0)
            return result;

        var matches = await reads.ResolveActivePathsAsync(baseNode.Id, normalized, ct);
        for (var k = 0; k < asked.Count; k++)
        {
            if (matches[k] is not { } match)
                continue;
            result[asked[k]] = match is { Kind: NodeKind.File, Current: { } version }
                ? new PathLookup.File(match.NodeId.Value, version.BlobHash.Value, version.Size, version.SourceMTime)
                : new PathLookup.NotAFile(match.Kind.ToString());
        }
        return result;
    }

    /// <summary>Possession proof of a link: the Blob is <c>Present</c> and the user uploaded a Version with that hash (current, previous or in the trash).</summary>
    public async Task<bool> IsBlobLinkableAsync(string sha256, Guid userId, CancellationToken ct)
    {
        if (!BlobHash.TryParse(sha256, out var hash))
            return false;
        var blob = await blobs.GetAsync(hash, ct);
        return blob is { State: BlobState.Present } && await reads.HasVersionUploadedByAsync(hash, new UserId(userId), ct);
    }

    public async Task<TrashFileResult> TrashFileUnderAsync(CurrentPrincipal principal, Guid fileNodeId, Guid ancestorNodeId, CancellationToken ct)
    {
        try
        {
            return await trash.TrashFileUnderAsync(principal, fileNodeId, ancestorNodeId, ct);
        }
        catch (Exception e) when (e is StorageBusyException or AuthorizationBusyException)
        {
            return new TrashFileResult.Busy();
        }
        catch (NodeException e) when (e.Code == NodeErrorCodes.NodeNotFound)
        {
            return new TrashFileResult.NotFound();
        }
    }

    public Task<long> CountActiveFilesUnderAsync(Guid nodeId, CancellationToken ct) => reads.CountActiveFilesUnderAsync(new NodeId(nodeId), ct);

    public NameValidationResult ValidateName(string name) =>
        NodeName.TryCreate(name ?? string.Empty, out var parsed)
            ? new NameValidationResult.Ok(parsed.NormalizedName)
            : new NameValidationResult.Invalid(StorageErrorCodes.InvalidName);

    public async Task<InteractiveAuthorizationResult> AuthorizeInteractiveUploadAsync(CurrentPrincipal principal, Guid parentNodeId, CancellationToken ct)
    {
        var parentId = new NodeId(parentNodeId);
        if (await nodes.GetAsync(parentId, ct) is not { } parent)
            return new InteractiveAuthorizationResult.Rejected(NodeErrorCodes.NodeNotFound);
        try
        {
            // Permission first: a caller without read access learns nothing about the node (storage.md 12.2).
            if (!(await guard.RequireAsync(principal, NodeActions.Write, parentNodeId, null, ct)).IsAllowed)
            {
                return new InteractiveAuthorizationResult.Rejected(await guard.CanReadAsync(principal, parentNodeId, ct)
                    ? StorageAuthorizationErrorCodes.NodeActionDenied
                    : NodeErrorCodes.NodeNotFound);
            }
        }
        catch (AuthorizationBusyException)
        {
            return new InteractiveAuthorizationResult.Rejected(StorageBusyException.Code);
        }

        if (parent.Kind == NodeKind.File)
            return new InteractiveAuthorizationResult.Rejected(NodeErrorCodes.NotAFolder);
        if (parent.State != NodeState.Active)
            return new InteractiveAuthorizationResult.Rejected(StorageErrorCodes.NodeInTrash);
        if ((await spaces.GetAsync(parent.SpaceId, ct))?.State != SpaceState.Active)
            return new InteractiveAuthorizationResult.Rejected(StorageErrorCodes.SpaceDeleting);

        // PathMaxSegments belongs to Backup; the tree's own depth limit is the bound Storage can answer for.
        return new InteractiveAuthorizationResult.Allowed(parent.SpaceId.Value, settings.Current.MaxNodeDepth);
    }

    public async Task<IReadOnlyList<QuotaShortfall>> CheckQuotaAsync(Guid spaceId, Guid userId, long bytes, CancellationToken ct)
    {
        var space = new SpaceId(spaceId);
        var user = new UserId(userId);
        var shortfalls = new List<QuotaShortfall>();
        await CheckAsync(UsageScope.ForSpace(space), "space", (await spaces.GetAsync(space, ct))?.QuotaBytes);
        await CheckAsync(UsageScope.ForUser(user), "user", (await userQuotas.GetAsync(user, ct))?.QuotaBytes);
        return shortfalls;

        async Task CheckAsync(UsageScope scope, string name, long? quota)
        {
            if (quota is not { } limit)
                return;
            var usage = await counters.GetAsync(scope, ct);
            var available = Math.Max(0, limit - usage.UsedBytes - usage.ReservedBytes);
            if (bytes > available)
                shortfalls.Add(new QuotaShortfall(name, bytes, available, bytes - available));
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
        catch (Exception e) when (e is StorageBusyException or AuthorizationBusyException)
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
