using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary>A Node as the confirmation shows it. Names are raw: whoever shows them sanitizes them.</summary>
/// <param name="Path">From the root of the Space, with the ancestors the principal cannot read as "…".</param>
/// <param name="FileCount">Active Files below a folder; null for a File.</param>
/// <param name="NodeCount">The Node and everything below it, the trashed ones included.</param>
/// <param name="SizeBytes">The current Version of a File; every Version of the subtree for a trash root.</param>
public sealed record TrashTarget(Guid NodeId, bool IsFile, string Name, string SpaceName, IReadOnlyList<string> Path, long? FileCount, int NodeCount, long? SizeBytes);

public sealed record VersionTarget(Guid VersionId, TrashTarget File, DateTimeOffset UploadedAt, long SizeBytes, bool IsCurrent);

/// <summary>
/// <c>DescribeTrashTarget</c>, <c>DescribeVersionTarget</c> (storage.md 14.1) and the fingerprint of their targets (14.3). The descriptions need
/// <c>read</c>; the fingerprint has no principal and takes no lock.
/// </summary>
public sealed class DescribeApprovalTargets(INodeRepository nodes, ISpaceRepository spaces, IFileVersionRepository versions, IIngestionReads reads, NodeAccessGuard guard,
    IAuthorizationQueries queries)
{
    /// <summary>Past these the permissions are not looked at one by one, and the answer is that not everything is read.</summary>
    private const int ReadCheckLimit = 10_000;

    /// <summary>
    /// Whether the principal reads the Node and everything below it: only then may what is below be counted to it, since a count is also about
    /// what it cannot see.
    /// </summary>
    public async Task<bool> ReadsAllBelowAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        var ids = await nodes.ListSubtreeIdsAsync(new NodeId(nodeId), ReadCheckLimit + 1, ct);
        if (ids.Count > ReadCheckLimit)
            return false;
        var decisions = await queries.AuthorizeManyAsync(principal, NodeActions.Read, ids.Select(x => x.Value).ToArray(), ct);
        return ids.All(x => decisions.TryGetValue(x.Value, out var decision) && decision is AuthorizationDecision.Allowed);
    }

    public async Task<TrashTarget> DescribeTrashTargetAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var access = await guard.RequireAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);

        var space = await spaces.GetAsync(node.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var path = new List<string>();
        var previousHidden = false;
        foreach (var ancestor in (await nodes.GetAncestorsAsync(node.Id, ct)).Where(a => a.Depth > 0 && !a.Node.IsRoot).OrderByDescending(a => a.Depth))
        {
            var visible = NodeAccessGuard.CoversAncestors(access.Basis) || await guard.CanReadAsync(principal, ancestor.Node.Id.Value, ct);
            if (visible || !previousHidden)
                path.Add(visible ? ancestor.Node.Name.Value : "…");
            previousHidden = !visible;
        }
        path.Add(node.Name.Value);

        var isFile = node.Kind == NodeKind.File;
        long? size = isFile ? (await versions.GetCurrentAsync(node.Id, ct))?.Size : null;
        if (node.IsTrashed && node.TrashRootId == node.Id)
            size = (await nodes.DescribeTrashRootsAsync([node.Id], ct)).GetValueOrDefault(node.Id)?.SizeBytes ?? size;
        return new TrashTarget(nodeId, isFile, node.Name.Value, space.Name.Value, path,
            isFile ? null : await reads.CountActiveFilesUnderAsync(node.Id, ct), await nodes.CountSubtreeAsync(node.Id, int.MaxValue, ct), size);
    }

    public async Task<VersionTarget> DescribeVersionTargetAsync(CurrentPrincipal principal, Guid nodeId, Guid versionId, string? sourceAddress, CancellationToken ct)
    {
        var file = await DescribeTrashTargetAsync(principal, nodeId, sourceAddress, ct);
        if (!file.IsFile)
            throw new NodeException(NodeErrorCodes.NotAFile);
        var version = await versions.GetAsync(new FileVersionId(versionId), ct);
        if (version is null || version.NodeId.Value != nodeId)
            throw new NodeException(NodeErrorCodes.VersionNotFound);
        return new VersionTarget(versionId, file, version.UploadedAt, version.Size, version.IsCurrent);
    }

    /// <summary>
    /// Which Node, and which Version if there is one, and where it is: what must still be the same when the approval runs. Counts and sizes are
    /// not here but in the hash of the view (Q154), so a change makes the approver look again without voiding the request.
    /// </summary>
    public async Task<object> FingerprintAsync(Guid nodeId, Guid? versionId, CancellationToken ct)
    {
        var id = new NodeId(nodeId);
        var node = await nodes.GetAsync(id, ct);
        var current = node is null ? null : await versions.GetCurrentAsync(id, ct);
        var version = versionId is { } v ? await versions.GetAsync(new FileVersionId(v), ct) : null;
        return new
        {
            nodeId,
            parentId = node?.ParentId?.Value,
            normalizedName = node?.Name.NormalizedName,
            state = node?.State.ToString(),
            currentVersionId = current?.Id.Value,
            versionId,
            versionIsCurrent = version is { NodeId.Value: var owner } && owner == nodeId ? version.IsCurrent : (bool?)null,
        };
    }
}
