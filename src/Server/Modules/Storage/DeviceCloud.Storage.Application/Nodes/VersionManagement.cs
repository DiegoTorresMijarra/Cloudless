using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Storage.Application.Nodes;

public sealed record RestoredVersion(Guid VersionId, Guid NodeId);

/// <summary>
/// <c>RestoreVersion</c> and <c>DeleteVersion</c> (issue 0058, storage.md 2.4, 5.2, 6.4). Both lock the Node of the File first, then the Blob, then the
/// counters (Space before users) and only then write: the global order of 6.4. The restore shares the quota and the write of a new Version with
/// <c>CommitVersion</c> through <see cref="VersionWriter"/>.
/// </summary>
public sealed class VersionManagement(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    private readonly VersionWriter writer = new(nodes, spaces, versions, overrides, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    private sealed record Restored(Node File, FileVersion Stored, FileVersion? Replaced, WrittenVersion Written, Guid SourceVersionId);

    private sealed record Deleted(Node File, FileVersion Version, IReadOnlyList<Guid> AncestorIds, IReadOnlyList<QuotaThresholdReached> Warnings);

    /// <summary>A new Version with the Blob of <paramref name="versionId"/>, current, counted for the quota. Needs <c>restore</c> on the File.</summary>
    public Task<RestoredVersion> RestoreAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, string? sourceAddress, CancellationToken ct) =>
        RestoreCheckedAsync(principal, nodeId, versionId, null, refuseDeviceRoot: false, sourceAddress, ct);

    /// <summary>Restores only if nothing would be lost, checked under the lock of the File (mcp.md 6.3); null if it would. Never under a DeviceRoot.</summary>
    /// <summary>
    /// The restore of an AI that nobody has been asked about: <c>null</c>, and nothing done, if a Version would be lost. It is decided under the
    /// lock of the File.
    /// </summary>
    public async Task<RestoredVersion?> RestoreWithoutLossAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, string? sourceAddress,
        CancellationToken ct)
    {
        try
        {
            return await RestoreCheckedAsync(principal, nodeId, versionId, lost =>
            {
                if (lost.Count > 0)
                    throw new LossException();
            }, refuseDeviceRoot: true, sourceAddress, ct);
        }
        catch (LossException)
        {
            return null;
        }
    }

    private sealed class LossException : Exception;

    /// <summary><see cref="RestoreAsync"/> with a last check, under the lock of the File, of the Versions it would lose.</summary>
    internal async Task<RestoredVersion> RestoreCheckedAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, Action<IReadOnlyList<Guid>>? check,
        bool refuseDeviceRoot, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await RequireFileAsync(principal, nodeId, [NodeActions.Restore], sourceAddress, ct);
        var by = new PrincipalRef(Enum.Parse<DomainPrincipalType>(principal.Type.ToString()), principal.PrincipalId, new UserId(principal.UserId));

        Restored restored;
        try
        {
            restored = await unitOfWork.ExecuteAsync(token => RestoreCoreAsync(node.Id, new FileVersionId(versionId), by, check, refuseDeviceRoot, token), ct);
        }
        catch (QuotaRejectedException rejected)
        {
            await writer.ReportRejectionAsync(principal, rejected.Rejection, ct);
            var (scope, _, quota, size) = rejected.Rejection;
            var current = await counters.GetAsync(scope, ct);
            throw new NodeException(StorageErrorCodes.QuotaExceeded, "A quota would be exceeded.")
            {
                Extensions = new Dictionary<string, object?>
                {
                    ["scope"] = rejected.ScopeName,
                    ["requiredBytes"] = size,
                    ["availableBytes"] = Math.Max(0, quota - current.UsedBytes - current.ReservedBytes),
                },
            };
        }
        catch (BlobMissingException missing)
        {
            // CancellationToken.None: a client that disconnects must not lose the audit entry of a Blob that is missing (as in NodeContent, 0057).
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.GcBlobMissing, AuditOutcome.Failed,
                node.Id.Value, null, new Dictionary<string, string> { ["hash"] = missing.Hash, ["versionId"] = missing.VersionId.ToString() }, sourceAddress), CancellationToken.None);
            throw;
        }
        catch (StorageDomainException e)
        {
            throw new NodeException(e.Code);
        }

        var (file, stored, replaced, written, source) = restored;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.VersionRestored,
            AuditOutcome.Succeeded, file.Id.Value, stored.Id.Value, new Dictionary<string, string>
            {
                ["restoredFromVersionId"] = source.ToString(),
                ["blobHash"] = stored.BlobHash.Value,
                ["size"] = stored.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["spaceId"] = file.SpaceId.Value.ToString(),
            }, sourceAddress), CancellationToken.None);
        await writer.PublishVersionEventsAsync(file, stored, replaced, written, CancellationToken.None);
        return new RestoredVersion(stored.Id.Value, file.Id.Value);
    }

    private async Task<Restored> RestoreCoreAsync(NodeId nodeId, FileVersionId sourceId, PrincipalRef by, Action<IReadOnlyList<Guid>>? check, bool refuseDeviceRoot, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        // 1. The Node of the File, FOR UPDATE: it serializes this restore with the commits, the deletions and the trash of the same File.
        var file = await LockActiveFileAsync(nodeId, ct);
        if (refuseDeviceRoot && await IsUnderDeviceRootAsync(file.Id.Value, ct))
            throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);

        // 2. Decide with the Versions of the File (they cannot change: it is locked) and the effective policy.
        var existing = await versions.ListAsync(file.Id, ct);
        var policy = await writer.EffectivePolicyAsync(file, ct);
        var admission = VersionHistory.Restore(existing, sourceId, FileVersionId.New(), by, null, policy.Enabled, now);
        check?.Invoke(VersionLoss.Of(existing, admission, policy, time.GetUtcNow()).Select(v => v.Id.Value).ToList());
        if (admission.Outcome != VersionOutcome.Created)
            throw new StorageDomainException(StorageErrorCodes.VersionAlreadyCurrent);
        var stored = admission.Stored!;

        // The version of the source belongs to this File (VersionHistory looked it up among its Versions): a foreign one is version_not_found.
        // 3. Blobs in hash order (the restored one and, with versioning off, the one that is replaced).
        var blob = await writer.LockBlobsAsync(stored.BlobHash, admission.Replaced, ct);
        if (blob is not { State: BlobState.Present })
            throw new BlobMissingException(stored.BlobHash.Value, sourceId.Value);

        // 4 and 5. Counters and the Version, shared with CommitVersion.
        var written = await writer.WriteAsync(file, admission, null, ct);
        return new Restored(file, stored, admission.Replaced, written, sourceId.Value);
    }

    /// <summary><c>PreviewRestoreVersion</c> (storage.md 14.1): the Versions that restoring would lose. Refuses as <see cref="RestoreAsync"/> does.</summary>
    public async Task<int> PreviewRestoreAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await RequireFileAsync(principal, nodeId, [NodeActions.Restore], sourceAddress, ct);
        try
        {
            return (await LostByRestoreAsync(node.Id.Value, versionId, ct)).Count;
        }
        catch (StorageDomainException e)
        {
            throw new NodeException(e.Code);
        }
    }

    /// <summary>Whether the Node lives under a <c>DeviceRoot</c>, which the AI only reads (storage.md 14.1). It authorizes nothing.</summary>
    internal async Task<bool> IsUnderDeviceRootAsync(Guid nodeId, CancellationToken ct) =>
        (await nodes.GetAncestorsAsync(new NodeId(nodeId), ct)).Any(a => a.Node.Kind == NodeKind.DeviceRoot);

    /// <summary>Whether restoring replaces the current content for good (versioning off), read without locks. It authorizes nothing.</summary>
    internal async Task<bool> ReplacesOnRestoreAsync(Guid nodeId, CancellationToken ct) =>
        await nodes.GetAsync(new NodeId(nodeId), ct) is { } file
        && !(await writer.EffectivePolicyAsync(file, ct)).Enabled
        && (await versions.ListAsync(file.Id, ct)).Any(v => v.IsCurrent);

    /// <summary>The Versions that restoring would lose, read without locks. It authorizes nothing.</summary>
    internal async Task<IReadOnlyList<Guid>> LostByRestoreAsync(Guid nodeId, Guid versionId, CancellationToken ct)
    {
        if (await nodes.GetAsync(new NodeId(nodeId), ct) is not { } file)
            return [];
        var existing = await versions.ListAsync(file.Id, ct);
        var policy = await writer.EffectivePolicyAsync(file, ct);
        var now = time.GetUtcNow();
        var by = new PrincipalRef(DomainPrincipalType.User, Guid.Empty, new UserId(Guid.Empty));
        var admission = VersionHistory.Restore(existing, new FileVersionId(versionId), FileVersionId.New(), by, null, policy.Enabled, now);
        return VersionLoss.Of(existing, admission, policy, now).Select(v => v.Id.Value).Order().ToList();
    }

    /// <summary>Deletes a non-current Version for good. Needs <c>delete</c> and <c>history</c> on the File and <paramref name="confirm"/>.</summary>
    public async Task DeleteAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, bool confirm, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await RequireFileAsync(principal, nodeId, [NodeActions.Delete, NodeActions.History], sourceAddress, ct);
        if (!confirm)
            throw new NodeException(NodeErrorCodes.ConfirmationRequired, "Deleting a Version is irreversible: confirm it.");

        Deleted deleted;
        try
        {
            deleted = await unitOfWork.ExecuteAsync(token => DeleteCoreAsync(node.Id, new FileVersionId(versionId), token), ct);
        }
        catch (StorageDomainException e)
        {
            throw new NodeException(e.Code);
        }

        var (file, version, ancestorIds, warnings) = deleted;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.VersionDeleted,
            AuditOutcome.Succeeded, file.Id.Value, version.Id.Value, new Dictionary<string, string>
            {
                ["blobHash"] = version.BlobHash.Value,
                ["size"] = version.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["spaceId"] = file.SpaceId.Value.ToString(),
                ["uploadedByUserId"] = version.UploadedByUserId.Value.ToString(),
            }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new FileVersionPurged(version.Id.Value, file.Id.Value, file.SpaceId.Value, version.BlobHash.Value, FilePurgeReason.Manual,
            ancestorIds, file.Name.Value, version.IsCurrent), CancellationToken.None);
        foreach (var warning in warnings)
            await events.PublishAsync(warning, CancellationToken.None);
    }

    private async Task<Deleted> DeleteCoreAsync(NodeId nodeId, FileVersionId versionId, CancellationToken ct)
    {
        var file = await LockActiveFileAsync(nodeId, ct);

        // Under the lock the Version is read again: a Version of another Node is as unknown as one that does not exist, and a commit that
        // promoted it while this request waited makes it current.
        var version = (await versions.ListAsync(file.Id, ct)).FirstOrDefault(v => v.Id == versionId)
                      ?? throw new StorageDomainException(StorageErrorCodes.VersionNotFound);
        if (version.IsCurrent)
            throw new StorageDomainException(StorageErrorCodes.CannotDeleteCurrentVersion);

        await writer.LockBlobsAsync(version.BlobHash, null, ct);
        var warnings = await writer.ApplyUsageAsync(file.SpaceId, UsagePlan.ForRemoval(version), version.Size, ct);
        var ancestorIds = await writer.AncestorIdsAsync(file, ct);

        await versions.DeleteAsync(version.Id, ct);
        await blobs.RemoveReferenceAsync(version.BlobHash, ct);
        return new Deleted(file, version, ancestorIds, warnings);
    }

    /// <summary>Locks the Node of the File (<c>FOR UPDATE</c>) and requires it to be active: <c>node_not_found</c> if it vanished, <c>node_in_trash</c> if it is in the trash.</summary>
    private async Task<Node> LockActiveFileAsync(NodeId nodeId, CancellationToken ct)
    {
        var file = (await nodes.LockNodesInOrderAsync([new NodeLockRequest(nodeId, NodeLockMode.Update)], ct)).FirstOrDefault(n => n.Id == nodeId)
                   ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        return file.State == NodeState.Active ? file : throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
    }

    /// <summary>The File and the permissions, before any lock (a denial must not hold locks): <c>node_not_found</c>, then the authorization, then <c>not_a_file</c>. Each action is explicit: none implies another.</summary>
    private async Task<Node> RequireFileAsync(CurrentPrincipal principal, Guid nodeId, string[] actions, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        foreach (var action in actions)
        {
            var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
            if (!access.IsAllowed)
                throw new NodeException(access.ErrorCode!);
        }
        return node.Kind == NodeKind.File ? node : throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has Versions.");
    }
}
