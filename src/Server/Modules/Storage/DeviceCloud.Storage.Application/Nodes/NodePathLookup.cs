using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

public static class PathLookupStatus
{
    public const string File = "file";
    public const string Folder = "folder";
    public const string Blocked = "blocked";
    public const string Missing = "missing";
    public const string ExistsHidden = "exists_hidden";
}

/// <summary>
/// One entry of the answer: <see cref="Path"/> as asked with either a <see cref="Status"/> or, when it is not a valid path, an
/// <see cref="Error"/>. The Node data goes only with <c>file</c> (all three) and <c>folder</c> (the id).
/// </summary>
public sealed record PathLookupEntry(string Path, string? Status, string? Error = null, Guid? NodeId = null, long? Size = null,
    DateTimeOffset? SourceMTime = null);

/// <summary>
/// What there is at many paths below a folder, before uploading to it (storage.md section 12.6). <c>write</c> on the base; what is below it is
/// evaluated in two batches (<c>read</c> and <c>write</c>) and is not audited: <c>exists_hidden</c> is an answer, not a denied access.
/// </summary>
public sealed class NodePathLookup(INodeRepository nodes, IIngestionReads reads, NodeAccessGuard guard, IAuthorizationQueries authorizationQueries,
    IStorageSettings settings)
{
    public const int MaxPaths = 1000;
    public const string InvalidRequest = "invalid_request";
    public const string InvalidPath = "invalid_path";

    public async Task<IReadOnlyList<PathLookupEntry>> LookupAsync(CurrentPrincipal principal, Guid baseNodeId, IReadOnlyList<string?>? paths,
        string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var baseId = new NodeId(baseNodeId);
        var baseNode = await nodes.GetAsync(baseId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var access = await guard.RequireAsync(principal, NodeActions.Write, baseNodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        if (baseNode.Kind == NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFolder, "Paths are looked up below a folder.");
        if (baseNode.State != NodeState.Active)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        if (paths is null || paths.Count > MaxPaths || paths.Any(p => p is null))
            throw new NodeException(InvalidRequest, $"Between 0 and {MaxPaths} paths.");

        var maxSegments = settings.Current.MaxNodeDepth;
        var parsed = paths.Select(p => Parse(p!, maxSegments)).ToList();
        var chains = await reads.ResolveActivePathChainsAsync(baseId, parsed.Select(p => p ?? []).ToList(), ct);

        var found = chains.SelectMany(c => c).Select(m => m.NodeId.Value).ToHashSet();
        var folders = chains.SelectMany((c, i) => c.Take((parsed[i]?.Count ?? 0) - 1))
            .Where(m => m.Kind != NodeKind.File).Select(m => m.NodeId.Value).ToHashSet();
        var readable = await AllowedAsync(principal, NodeActions.Read, found, ct);
        var writable = await AllowedAsync(principal, NodeActions.Write, folders, ct);

        return paths.Select((path, i) => parsed[i] is { } segments
            ? Entry(path!, segments.Count, chains[i], readable, writable)
            : new PathLookupEntry(path!, null, InvalidPath)).ToList();
    }

    /// <summary>
    /// The normalized names of a path relative to the base, or null if some segment is not a name (empty ones included) or there are more
    /// than <paramref name="maxSegments"/>; the segments are counted before any of them is allocated.
    /// </summary>
    private static List<string>? Parse(string path, int maxSegments)
    {
        if (path.AsSpan().Count('/') >= maxSegments)
            return null;

        var segments = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (!NodeName.TryCreate(segment, out var name))
                return null;
            segments.Add(name.NormalizedName);
        }

        return segments;
    }

    private async Task<HashSet<Guid>> AllowedAsync(CurrentPrincipal principal, string action, HashSet<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : (await authorizationQueries.AuthorizeManyAsync(principal, action, ids, ct))
                .Where(d => d.Value is AuthorizationDecision.Allowed).Select(d => d.Key).ToHashSet();

    /// <summary>Level by level: it stops, with no data, at the first Node the principal cannot read or folder it cannot write in.</summary>
    private static PathLookupEntry Entry(string path, int length, IReadOnlyList<PathMatch> chain, HashSet<Guid> readable, HashSet<Guid> writable)
    {
        for (var level = 0; level < chain.Count; level++)
        {
            var node = chain[level];
            if (!readable.Contains(node.NodeId.Value))
                return new PathLookupEntry(path, PathLookupStatus.ExistsHidden);
            if (level == length - 1)
                return node.Kind == NodeKind.File
                    ? new PathLookupEntry(path, PathLookupStatus.File, null, node.NodeId.Value, node.Current?.Size, node.Current?.SourceMTime)
                    : new PathLookupEntry(path, PathLookupStatus.Folder, null, node.NodeId.Value);
            if (node.Kind == NodeKind.File)
                return new PathLookupEntry(path, PathLookupStatus.Blocked);
            if (!writable.Contains(node.NodeId.Value))
                return new PathLookupEntry(path, PathLookupStatus.ExistsHidden);
        }

        return new PathLookupEntry(path, PathLookupStatus.Missing);
    }
}
