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
    private readonly VersionWriter writer = new(nodes, spaces, versions, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    private sealed record Restored(Node File, FileVersion Stored, FileVersion? Replaced, WrittenVersion Written, Guid SourceVersionId);

    private sealed record Deleted(Node File, FileVersion Version, IReadOnlyList<Guid> AncestorIds, IReadOnlyList<QuotaThresholdReached> Warnings);

    /// <summary>A new Version with the Blob of <paramref name="versionId"/>, current, counted for the quota. Needs <c>restore</c> on the File.</summary>
    public async Task<RestoredVersion> RestoreAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, string? sourceAddress, CancellationToken ct)
    {
        var node = await RequireFileAsync(principal, nodeId, [NodeActions.Restore], sourceAddress, ct);
        var by = new PrincipalRef(Enum.Parse<DomainPrincipalType>(principal.Type.ToString()), principal.PrincipalId, new UserId(principal.UserId));

        Restored restored;
        try
        {
            restored = await unitOfWork.ExecuteAsync(token => RestoreCoreAsync(node.Id, new FileVersionId(versionId), by, token), ct);
        }
        catch (QuotaRejectedException rejected)
        {
            await writer.ReportRejectionAsync(principal, rejected.Rejection, ct);
            throw new NodeException(StorageErrorCodes.QuotaExceeded, "A quota would be exceeded.")
            {
                Extensions = new Dictionary<string, object?> { ["scope"] = rejected.ScopeName },
            };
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
            }, sourceAddress), ct);
        await writer.PublishVersionEventsAsync(file, stored, replaced, written, ct);
        return new RestoredVersion(stored.Id.Value, file.Id.Value);
    }

    private async Task<Restored> RestoreCoreAsync(NodeId nodeId, FileVersionId sourceId, PrincipalRef by, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        // 1. The Node of the File, FOR UPDATE: it serializes this restore with the commits, the deletions and the trash of the same File.
        var file = (await nodes.LockNodesInOrderAsync([new NodeLockRequest(nodeId, NodeLockMode.Update)], ct)).FirstOrDefault(n => n.Id == nodeId)
                   ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (file.State != NodeState.Active)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);

        // 2. Decide with the Versions of the File (they cannot change: it is locked) and the effective policy.
        var existing = await versions.ListAsync(file.Id, ct);
        var policy = await overrides.FindNearestAsync(file.Id, ct)
                     ?? (await spaces.GetAsync(file.SpaceId, ct))?.Versioning
                     ?? VersioningPolicy.Default;
        var admission = VersionHistory.Restore(existing, sourceId, FileVersionId.New(), by, null, policy.Enabled, now);
        if (admission.Outcome != VersionOutcome.Created)
            throw new StorageDomainException(StorageErrorCodes.VersionAlreadyCurrent);
        var stored = admission.Stored!;

        // The version of the source belongs to this File (VersionHistory looked it up among its Versions): a foreign one is version_not_found.
        // 3. Blobs in hash order (the restored one and, with versioning off, the one that is replaced).
        var blob = await writer.LockBlobsAsync(stored.BlobHash, admission.Replaced, ct);
        if (blob is not { State: BlobState.Present })
            throw new NodeException(NodeErrorCodes.BlobMissing, "The Blob of the Version is not available.");

        // 4 and 5. Counters and the Version, shared with CommitVersion.
        var written = await writer.WriteAsync(file, admission, ct);
        return new Restored(file, stored, admission.Replaced, written, sourceId.Value);
    }

    /// <summary>Deletes a non-current Version for good. Needs <c>delete</c> and <c>history</c> on the File and <paramref name="confirm"/>.</summary>
    public async Task DeleteAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, bool confirm, string? sourceAddress, CancellationToken ct)
    {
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
            }, sourceAddress), ct);
        await events.PublishAsync(new FileVersionPurged(version.Id.Value, file.Id.Value, file.SpaceId.Value, version.BlobHash.Value, FilePurgeReason.Manual,
            ancestorIds, file.Name.Value, version.IsCurrent), ct);
        foreach (var warning in warnings)
            await events.PublishAsync(warning, ct);
    }

    private async Task<Deleted> DeleteCoreAsync(NodeId nodeId, FileVersionId versionId, CancellationToken ct)
    {
        var file = (await nodes.LockNodesInOrderAsync([new NodeLockRequest(nodeId, NodeLockMode.Update)], ct)).FirstOrDefault(n => n.Id == nodeId)
                   ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (file.State != NodeState.Active)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);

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

    /// <summary>The File and the permissions, before any lock (a denial must not hold locks). Each action is explicit: none implies another.</summary>
    private async Task<Node> RequireFileAsync(CurrentPrincipal principal, Guid nodeId, string[] actions, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has Versions.");
        foreach (var action in actions)
        {
            var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
            if (!access.IsAllowed)
                throw new NodeException(access.ErrorCode!);
        }
        return node;
    }
}
