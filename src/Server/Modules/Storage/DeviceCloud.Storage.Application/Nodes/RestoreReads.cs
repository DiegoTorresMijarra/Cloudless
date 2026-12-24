using System.Globalization;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// The restore reads of storage.md 13.2 (issue 0183), the implementation of <see cref="IStorageRestoreReads"/>. What the principal cannot read
/// answers as if it did not exist, with <c>storage.access.denied</c> in the audit.
/// </summary>
public sealed class RestoreReads(
    INodeRepository nodes,
    IFileVersionRepository versions,
    IRestoreTreeReads tree,
    IStorageReadSnapshot snapshot,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuthorizationService authorization,
    IAuthorizationQueries authorizationQueries,
    ICursorProtector cursors,
    IBlobStore blobs,
    NodeContent content) : IStorageRestoreReads
{
    public async Task<RestoreResolveResult> ResolvePathAsync(CurrentPrincipal principal, Guid baseNodeId, IReadOnlyList<string> segments,
        bool includeTrash, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(baseNodeId), ct);
        if (node is null || !await CanReadOrAuditAsync(principal, node, audited: true, ct) || (node.IsTrashed && !includeTrash))
            return new RestoreResolveResult.NotFound();

        var names = new List<string>(segments.Count);
        foreach (var segment in segments)
        {
            if (!NodeName.TryCreate(segment, out var name))
                return new RestoreResolveResult.NotFound();
            var children = await tree.FindChildrenAsync(node.Id, name.NormalizedName, includeTrash, ct);
            if (children.Count == 0)
                return new RestoreResolveResult.NotFound();
            node = children[0];
            if (!await CanReadOrAuditAsync(principal, node, audited: false, ct))
                return new RestoreResolveResult.NotFound();
            names.Add(node.Name.Value);
        }

        return new RestoreResolveResult.Found(node.Id.Value, KindOf(node.Kind), string.Join('/', names), node.IsTrashed);
    }

    public async Task<RestoreListingPage> ListAsync(CurrentPrincipal principal, Guid nodeId, bool recursive, DateTimeOffset? at, bool includeTrash,
        string? cursor, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var root = await nodes.GetAsync(new NodeId(nodeId), ct);
        if (root is null)
            return new RestoreListingPage.NotFound();
        var access = await guard.RequireAsync(principal, NodeActions.Read, nodeId, null, ct);
        if (!access.IsAllowed || (root.IsTrashed && !includeTrash))
            return new RestoreListingPage.NotFound();

        var current = settings.Current;
        var query = string.Create(CultureInfo.InvariantCulture, $"{nodeId:D}|{recursive}|{includeTrash}|{at?.UtcTicks}");
        RestorePosition? after = null;
        if (cursor is not null)
        {
            var text = cursors.Unprotect(CursorPurpose.Restore, principal.UserId, query, cursor);
            if (text is null || (after = Decode(text)) is null)
                return new RestoreListingPage.InvalidCursor();
        }

        // A decision that covers the Space covers every Node below a readable one: nothing to filter (storage.md 12.2).
        var covered = NodeAccessGuard.CoversAncestors(access.Basis);
        return await snapshot.ReadAsync(async token =>
        {
            if (root.Kind == NodeKind.File)
            {
                var own = await VersionsAsync(principal, [root.Id], at, token);
                IReadOnlyList<RestoreEntry> single = own.TryGetValue(root.Id, out var file) ? [EntryOf(root, "", file)] : [];
                return new RestoreListingPage.Listed(single, null);
            }

            return await ListFolderAsync(principal, root, recursive, at, includeTrash, after, query, covered, limit, current, token);
        }, ct);
    }

    private async Task<RestoreListingPage> ListFolderAsync(CurrentPrincipal principal, Node root, bool recursive, DateTimeOffset? at,
        bool includeTrash, RestorePosition? after, string query, bool covered, int limit, StorageSettingsSnapshot current, CancellationToken ct)
    {
        var seen = new Dictionary<NodeId, Node> { [root.Id] = root };
        var candidates = new Dictionary<Guid, RestoreCandidate>();
        var files = new Dictionary<NodeId, FileState>();
        var maxDepth = recursive ? int.MaxValue : 1;

        // A recursive listing starts with the listed folder itself, at depth 0; a plain one only has the children.
        async Task<Page<RestoreCandidate>> Read(int take, string? position, CancellationToken token)
        {
            var from = position is null ? null : Decode(position);
            var block = new List<RestoreCandidate>();
            if (from is null && recursive)
                block.Add(new RestoreCandidate(root, 0));
            // One more than asked, to know whether there is anything after the block.
            var below = await tree.ListSubtreeAsync(root.Id, maxDepth, includeTrash, from is { Depth: 0 } ? null : from, take + 1 - block.Count, token);
            block.AddRange(below);
            var more = block.Count > take;
            if (more)
                block.RemoveAt(block.Count - 1);
            foreach (var candidate in block)
            {
                candidates[candidate.Node.Id.Value] = candidate;
                seen[candidate.Node.Id] = candidate.Node;
            }
            return new Page<RestoreCandidate>(block, more ? "more" : null);
        }

        // Which candidates the page shows: readable through every folder up to the listed one, and, for a File, with a Version to restore.
        async Task<HashSet<Guid>> VisibleAsync(IReadOnlyCollection<Guid> ids, CancellationToken token)
        {
            var block = ids.Select(id => candidates[id].Node).ToList();
            var visible = covered ? block : await ReadableAsync(principal, root, block, seen, token);
            var found = await VersionsAsync(principal, visible.Where(n => n.Kind == NodeKind.File).Select(n => n.Id).ToList(), at, token);
            foreach (var (id, state) in found)
                files[id] = state;
            return visible.Where(n => n.Kind != NodeKind.File || found.ContainsKey(n.Id)).Select(n => n.Id.Value).ToHashSet();
        }

        var page = await ReadFilteredScan.ScanAsync(Read, Encode, c => c.Node.Id.Value, VisibleAsync, limit, current.RestoreListingMaxScan,
            after is null ? null : Encode(after), ct);

        // A page resumed by a cursor has not seen the folders between the listed one and its items.
        var missing = page.Items.Where(c => c.Depth > 1 && !seen.ContainsKey(c.Node.ParentId!.Value)).Select(c => c.Node.Id).ToList();
        if (missing.Count > 0)
            foreach (var ancestor in await tree.ListAncestorsWithinAsync(root.Id, missing, ct))
                seen[ancestor.Id] = ancestor;

        var items = page.Items.Select(c => EntryOf(c.Node, PathOf(root, c.Node, seen), files.GetValueOrDefault(c.Node.Id))).ToList();
        var next = page.NextCursor is null
            ? null
            : cursors.Protect(CursorPurpose.Restore, principal.UserId, query, page.NextCursor, current.CursorLifetime);
        return new RestoreListingPage.Listed(items, next);
    }

    /// <summary>Those of <paramref name="block"/> the principal can read along with every folder between them and <paramref name="root"/>.</summary>
    private async Task<List<Node>> ReadableAsync(CurrentPrincipal principal, Node root, List<Node> block, Dictionary<NodeId, Node> seen,
        CancellationToken ct)
    {
        var below = block.Where(n => n.Id != root.Id).ToList();
        foreach (var ancestor in await tree.ListAncestorsWithinAsync(root.Id, below.Select(n => n.Id).ToList(), ct))
            seen[ancestor.Id] = ancestor;

        var check = new HashSet<Guid>();
        foreach (var node in below)
            for (var step = node; step.Id != root.Id && check.Add(step.Id.Value); step = seen[step.ParentId!.Value])
            {
            }

        var decisions = await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, check, ct);
        bool Readable(Node node)
        {
            for (var step = node; step.Id != root.Id; step = seen[step.ParentId!.Value])
                if (decisions[step.Id.Value] is not AuthorizationDecision.Allowed)
                    return false;
            return true;
        }

        return block.Where(Readable).ToList();
    }

    public async Task<RestoreVersionsResult> ListVersionsAsync(CurrentPrincipal principal, Guid fileNodeId, bool includeTrash, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(fileNodeId), ct);
        if (node is null || !(await guard.RequireAsync(principal, NodeActions.Read, fileNodeId, null, ct)).IsAllowed
            || node.Kind != NodeKind.File || (node.IsTrashed && !includeTrash))
            return new RestoreVersionsResult.NotFound();

        // Without history only the current Version shows. It is a narrower answer, not a denial: nothing is audited.
        var history = await authorization.AuthorizeAsync(principal, NodeActions.History, fileNodeId, ct) is AuthorizationDecision.Allowed;
        var all = (await versions.ListAsync(node.Id, ct)).ToList();
        all.Sort((a, b) => FileVersion.CompareByKey(b, a));
        var shown = all.Where(v => history || v.IsCurrent)
            .Select(v => new RestoreVersion(v.Id.Value, v.Size, v.BlobHash.Value, v.SourceMTime, v.UploadedAt, v.IsCurrent, v.DeviceId?.Value))
            .ToList();
        return new RestoreVersionsResult.Found(fileNodeId, node.IsTrashed, shown);
    }

    public async Task<VersionReadResult> OpenVersionAsync(CurrentPrincipal principal, Guid versionId, CancellationToken ct)
    {
        var version = await versions.GetAsync(new FileVersionId(versionId), ct);
        var node = version is null ? null : await nodes.GetAsync(version.NodeId, ct);
        if (version is null || node is null)
            return new VersionReadResult.NotFound();
        var action = version.IsCurrent ? NodeActions.Read : NodeActions.History;
        if (!(await guard.RequireAsync(principal, action, node.Id.Value, null, ct)).IsAllowed)
            return new VersionReadResult.NotFound();

        if (!await blobs.ExistsAsync(version.BlobHash, ct))
        {
            await content.BlobMissingAsync(principal, node.Id.Value, version, new BlobNotFoundException(version.BlobHash), null);
            return new VersionReadResult.BlobMissing();
        }

        return new VersionReadResult.Found(
            (range, token) => blobs.OpenReadAsync(version.BlobHash, range is { } r ? new ByteRange(r.Offset, r.Length) : null, token),
            version.Size, version.BlobHash.Value, node.Id.Value, node.IsTrashed);
    }

    /// <summary>Audits the denial; the superadmin access, if any, is audited only for the Node the caller named.</summary>
    private async Task<bool> CanReadOrAuditAsync(CurrentPrincipal principal, Node node, bool audited, CancellationToken ct)
    {
        if (!audited && await guard.CanReadAsync(principal, node.Id.Value, ct))
            return true;
        return (await guard.RequireAsync(principal, NodeActions.Read, node.Id.Value, null, ct)).IsAllowed;
    }

    /// <summary>The Version each File restores (the current one, or the newest by key among those uploaded until <paramref name="at"/>).
    /// Without <c>history</c> a File shows only its current Version, as if it had no other: an older one is left out, not audited.</summary>
    private async Task<Dictionary<NodeId, FileState>> VersionsAsync(CurrentPrincipal principal, IReadOnlyCollection<NodeId> fileIds,
        DateTimeOffset? at, CancellationToken ct)
    {
        var found = new Dictionary<NodeId, FileState>();
        if (fileIds.Count == 0)
            return found;
        foreach (var group in (await tree.ListVersionsManyAsync(fileIds, ct)).GroupBy(v => v.NodeId))
        {
            FileVersion? chosen = null;
            var count = 0;
            foreach (var version in group)
            {
                count++;
                if (at is { } until ? version.UploadedAt > until : !version.IsCurrent)
                    continue;
                if (chosen is null || FileVersion.CompareByKey(version, chosen) > 0)
                    chosen = version;
            }
            if (chosen is not null)
                found[group.Key] = new FileState(chosen, count);
        }

        // Asked once for the whole block, and only about the Files that have a history to hide.
        var withHistory = found.Where(f => f.Value.Count > 1).Select(f => f.Key).ToList();
        if (withHistory.Count == 0)
            return found;
        var decisions = await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.History, withHistory.Select(id => id.Value).ToList(), ct);
        foreach (var id in withHistory)
        {
            if (decisions[id.Value] is AuthorizationDecision.Allowed)
                continue;
            if (found[id].Version.IsCurrent)
                found[id] = found[id] with { Count = 1 };
            else
                found.Remove(id);
        }
        return found;
    }

    private sealed record FileState(FileVersion Version, int Count);

    private static RestoreEntry EntryOf(Node node, string path, FileState? file) =>
        new(node.Id.Value, path, KindOf(node.Kind), file?.Version.Id.Value, file?.Version.Size, file?.Version.BlobHash.Value,
            file?.Version.SourceMTime, file?.Count, node.IsTrashed, node.TrashedAt);

    private static string PathOf(Node root, Node node, Dictionary<NodeId, Node> seen)
    {
        var names = new Stack<string>();
        for (var step = node; step.Id != root.Id; step = seen[step.ParentId!.Value])
            names.Push(step.Name.Value);
        return string.Join('/', names);
    }

    private static StorageNodeKind KindOf(NodeKind kind) => kind switch
    {
        NodeKind.File => StorageNodeKind.File,
        NodeKind.DeviceRoot => StorageNodeKind.DeviceRoot,
        _ => StorageNodeKind.Folder,
    };

    // The position of a listing: the sort key of a Node. The name goes last because it can hold the separator.
    private static string Encode(RestoreCandidate c) =>
        Encode(new RestorePosition(c.Depth, c.Node.ParentId?.Value ?? Guid.Empty, c.Node.Name.NormalizedName, c.Node.Id.Value));

    private static string Encode(RestorePosition p) =>
        string.Create(CultureInfo.InvariantCulture, $"{p.Depth}|{p.ParentId:D}|{p.Id:D}|{p.NormalizedName}");

    private static RestorePosition? Decode(string position)
    {
        var parts = position.Split('|', 4);
        return parts.Length == 4 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var depth)
            && Guid.TryParse(parts[1], out var parent) && Guid.TryParse(parts[2], out var id)
                ? new RestorePosition(depth, parent, parts[3], id)
                : null;
    }
}
