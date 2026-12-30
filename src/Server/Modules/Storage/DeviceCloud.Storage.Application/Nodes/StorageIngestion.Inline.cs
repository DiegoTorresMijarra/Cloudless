using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>What a commit is about to do, read under the lock of the parent and of the File.</summary>
internal sealed record LockedCommit(Node File, bool FileCreated, bool UnderDeviceRoot, IReadOnlyList<FileVersion> Existing, VersionAdmission Admission,
    IReadOnlyList<FileVersion> Lost);

/// <summary>What an inline write would do, read without locks. <see cref="File"/> is the one that would receive the new Version.</summary>
internal sealed record InlinePlan(Node Parent, NodeName Name, Node? File, Guid? CurrentVersionId, IReadOnlyList<Guid> Lost, bool Replaces,
    bool UnderDeviceRoot);

public sealed partial class StorageIngestion
{
    /// <summary>The state that an inline write depends on. It refuses nothing and authorizes nothing.</summary>
    internal async Task<InlinePlan?> PlanStateAsync(Guid parentId, string rawName, NamePolicy namePolicy, BlobHash hash, long size, CancellationToken ct)
    {
        if (!NodeName.TryCreate(rawName, out var name) || await nodes.GetAsync(new NodeId(parentId), ct) is not { } parent)
            return null;
        var underDeviceRoot = (await nodes.GetAncestorsAsync(parent.Id, ct)).Any(a => a.Node.Kind == NodeKind.DeviceRoot);
        var found = namePolicy == NamePolicy.AddVersion ? await nodes.FindActiveChildAsync(parent.Id, name.NormalizedName, ct) : null;
        if (found is not { Kind: NodeKind.File })
            return new InlinePlan(parent, name, null, null, [], false, underDeviceRoot);

        var existing = await versions.ListAsync(found.Id, ct);
        var policy = await writer.EffectivePolicyAsync(found, ct);
        var now = time.GetUtcNow();
        var probe = new FileVersion(FileVersionId.New(), found.Id, hash, size, now, now,
            new PrincipalRef(DomainPrincipalType.User, Guid.Empty, new UserId(Guid.Empty)), null);
        var admission = VersionHistory.Admit(existing, probe, policy.Enabled, now, makeCurrent: true);
        return new InlinePlan(parent, name, found, existing.FirstOrDefault(v => v.IsCurrent)?.Id.Value,
            VersionLoss.Of(existing, admission, policy, now).Select(v => v.Id.Value).Order().ToList(), admission.Replaced is not null, underDeviceRoot);
    }

    /// <summary>The refusals of an inline write before anything is stored (storage.md 14.1), and what it would do.</summary>
    internal async Task<InlinePlan> CheckInlineAsync(CurrentPrincipal principal, InlineWriteRequest request, BlobHash hash, long size, bool fromAi,
        string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var parent = await nodes.GetAsync(new NodeId(request.ParentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireWriteAsync(principal, parent.Id.Value, sourceAddress, ct);
        if (parent.Kind == NodeKind.File)
            throw new NodeException(StorageErrorCodes.ParentNotFolder);
        if (parent.State != NodeState.Active)
            throw new NodeException(StorageErrorCodes.NodeInTrash);
        if (fromAi && (await nodes.GetAncestorsAsync(parent.Id, ct)).Any(a => a.Node.Kind == NodeKind.DeviceRoot))
            throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);
        if (!NodeName.TryCreate(request.Name, out var name))
            throw new NodeException(StorageErrorCodes.InvalidName);
        var found = await nodes.FindActiveChildAsync(parent.Id, name.NormalizedName, ct);
        if (found is not null && (request.NamePolicy == NamePolicy.FailIfExists
                || (request.NamePolicy == NamePolicy.AddVersion && found.Kind != NodeKind.File)))
            throw new NodeException(StorageErrorCodes.NameConflict);
        if (found is not null && request.NamePolicy == NamePolicy.AddVersion)
            await RequireWriteAsync(principal, found.Id.Value, sourceAddress, ct);
        return await PlanStateAsync(request.ParentId, request.Name, request.NamePolicy, hash, size, ct)
            ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
    }

    internal async Task<bool> HasBlobAsync(BlobHash hash, long size, CancellationToken ct) =>
        await blobs.GetAsync(hash, ct) is { State: BlobState.Present } blob && blob.Size == size;

    /// <summary>
    /// Commits a stored Blob as the current Version. <paramref name="check"/> sees what the commit is about to do under the locks and refuses it by
    /// throwing; a DeviceRoot is refused there too when the write comes from an AI.
    /// </summary>
    internal async Task<InlineWriteResult.Written> CommitInlineAsync(CurrentPrincipal principal, InlineWriteRequest request, BlobHash hash, long size,
        bool fromAi, Action<LockedCommit> check, CancellationToken ct)
    {
        var replaced = false;
        var commit = new CommitVersionRequest(request.ParentId, request.Name, hash.Value, size, time.GetUtcNow(), null,
            NamePolicy: request.NamePolicy, MakeCurrent: true, IdempotencyKey: null);
        var result = await CommitGuardedAsync(principal, commit, locked =>
        {
            if (fromAi && locked.UnderDeviceRoot)
                throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);
            check(locked);
            replaced = locked.Admission.Replaced is not null;
        }, ct);

        switch (result)
        {
            case CommitVersionResult.Created created:
                return new InlineWriteResult.Written(created.NodeId, created.VersionId, created.FinalName ?? request.Name, created.IsCurrent, replaced);
            case CommitVersionResult.Unchanged:
                // The content is already the current one: the write succeeded without a new Version.
                NodeName.TryCreate(request.Name, out var name);
                var file = await nodes.FindActiveChildAsync(new NodeId(request.ParentId), name.NormalizedName, CancellationToken.None)
                    ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                var current = await versions.GetCurrentAsync(file.Id, CancellationToken.None) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                return new InlineWriteResult.Written(file.Id.Value, current.Id.Value, file.Name.Value, true, false);
            case CommitVersionResult.NameConflict:
                throw new NodeException(StorageErrorCodes.NameConflict);
            case CommitVersionResult.Denied:
                throw new NodeException(StorageAuthorizationErrorCodes.NodeActionDenied);
            case CommitVersionResult.BlobUnavailable:
                throw new NodeException(NodeErrorCodes.BlobUnavailable);
            case CommitVersionResult.NodeInTrash:
                throw new NodeException(StorageErrorCodes.NodeInTrash);
            case CommitVersionResult.QuotaExceeded quota:
                throw new NodeException(StorageErrorCodes.QuotaExceeded) { Extensions = new Dictionary<string, object?> { ["scope"] = quota.Scope } };
            case CommitVersionResult.Invalid invalid:
                throw new NodeException(invalid.Code);
            case CommitVersionResult.Busy:
                throw new StorageBusyException("The inline write could not take its locks.");
            default:
                throw new InvalidOperationException($"Unexpected commit result {result.GetType().Name}.");
        }
    }

    private async Task RequireWriteAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, NodeActions.Write, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(await guard.CanReadAsync(principal, nodeId, ct) ? access.ErrorCode! : NodeErrorCodes.NodeNotFound);
    }
}
