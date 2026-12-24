using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

public sealed record SearchCurrentView(long Size, DateTimeOffset UploadedAt);

/// <summary>A result: <c>Path</c> goes from the searched Node (included) to the parent of the result; <c>ParentId</c> is null if the parent cannot be read.</summary>
public sealed record SearchResultView(Guid Id, string Kind, string Name, Guid? ParentId, IReadOnlyList<PathItem> Path, SearchCurrentView? Current);

public sealed record SearchPage(IReadOnlyList<SearchResultView> Items, string? NextCursor);

/// <summary>What a client needs to know before searching or downloading (storage.md 12.3).</summary>
public sealed record StorageLimits(int SearchMinChars, int ZipMaxFiles, long ZipMaxBytes);

/// <summary>Issue 0140: search by name under a Node. Without <c>read</c> on a result it is not listed.</summary>
public sealed class SearchNodes(
    INodeRepository nodes,
    INodeSearch search,
    IFileVersionRepository versions,
    NodeAccessGuard guard,
    IAuthorizationQueries authorizationQueries,
    ICursorProtector cursors,
    IStorageSettings settings)
{
    public const int MaxTermLength = 100;
    public const int DefaultPageSize = 100;

    public Task<SearchPage> SearchAsync(CurrentPrincipal principal, Guid nodeId, string? q, int? limit, string? cursor, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var root = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var access = await guard.RequireAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
            if (!access.IsAllowed)
                throw new NodeException(access.ErrorCode!);
            var basis = access.Basis;

            var current = settings.Current;
            var term = TermOf(q, current.SearchMinChars);
            if (limit is < 1)
                throw new NodeException(NodeErrorCodes.InvalidLimit, "limit must be at least 1.");
            var size = Math.Min(limit ?? DefaultPageSize, DefaultPageSize);
            var query = $"{nodeId:D}/{term.Normalized}"; // '/' is not valid in a name, and the id has a fixed length
            var position = string.IsNullOrEmpty(cursor)
                ? null
                : cursors.Unprotect(CursorPurpose.Search, principal.UserId, query, cursor)
                    ?? throw new NodeException(NodeErrorCodes.InvalidCursor, "The cursor is not valid.");

            // A file has no descendants; and no name has a NUL, which PostgreSQL does not accept in a parameter.
            if (root.Kind == NodeKind.File || term.Normalized.Contains('\0'))
                return new SearchPage([], null);

            Task<Page<NodeSearchHit>> Read(int take, string? after, CancellationToken token) =>
                search.SearchAsync(root.Id, term.ContainsPattern, after, take, token);

            // A decision that covers the Space covers every descendant that can be read: nothing to filter (storage.md 12.2).
            var page = basis is DecisionBasis.Owner or DecisionBasis.Superadmin or DecisionBasis.AdminAssignment
                ? await Read(size, position, ct)
                : await ReadFilteredScan.ScanAsync(Read, INodeSearch.PositionOf, h => h.Id.Value,
                    (ids, token) => ReadableAsync(principal, ids, token), size, current.SearchMaxScan, position, ct);

            var items = await ViewsAsync(principal, root.Id, basis, page.Items, ct);
            return new SearchPage(items, page.NextCursor is null
                ? null
                : cursors.Protect(CursorPurpose.Search, principal.UserId, query, page.NextCursor, current.CursorLifetime));
        });

    private static NameSearchTerm TermOf(string? q, int minChars)
    {
        var tooShort = new NodeException(NodeErrorCodes.SearchQueryTooShort, $"The search needs at least {minChars} characters.")
        {
            Extensions = new Dictionary<string, object?> { ["minChars"] = minChars },
        };
        if (q is null)
            throw tooShort;
        NameSearchTerm term;
        try
        {
            term = NameSearchTerm.From(q);
        }
        catch (ArgumentException)
        {
            throw tooShort; // not a string of characters (a lone surrogate): there is nothing to search
        }
        if (term.Normalized.Length < minChars)
            throw tooShort;
        if (term.Normalized.Length > MaxTermLength)
            throw new NodeException(NodeErrorCodes.SearchQueryTooLong, $"The search accepts up to {MaxTermLength} characters.");
        return term;
    }

    private async Task<IReadOnlyList<SearchResultView>> ViewsAsync(
        CurrentPrincipal principal, NodeId rootId, DecisionBasis? basis, IReadOnlyList<NodeSearchHit> hits, CancellationToken ct)
    {
        if (hits.Count == 0)
            return [];
        var ancestors = await search.AncestorsWithinAsync(rootId, hits.Select(h => h.Id.Value).ToList(), ct);
        var ids = ancestors.Select(a => a.AncestorId).Distinct().ToList();
        var readable = NodeAccessGuard.CoversAncestors(basis) ? ids.ToHashSet() : await ReadableAsync(principal, ids, ct);
        readable.Add(rootId.Value);
        var chains = ancestors.ToLookup(a => a.NodeId);

        var currentVersions = await versions.GetCurrentManyAsync(hits.Where(h => h.Kind == NodeKind.File).Select(h => h.Id).ToList(), ct);
        var items = new List<SearchResultView>(hits.Count);
        foreach (var hit in hits)
        {
            var path = new List<PathItem>();
            foreach (var ancestor in chains[hit.Id.Value].OrderByDescending(a => a.Depth))
                PathItem.Append(path, readable.Contains(ancestor.AncestorId), ancestor.AncestorId, ancestor.Name);
            var version = currentVersions.GetValueOrDefault(hit.Id);
            items.Add(new SearchResultView(hit.Id.Value, hit.Kind.ToString().ToLowerInvariant(), hit.Name.Value,
                hit.ParentId is { } p && readable.Contains(p.Value) ? p.Value : null, path,
                version is null ? null : new SearchCurrentView(version.Size, version.UploadedAt)));
        }
        return items;
    }

    private async Task<HashSet<Guid>> ReadableAsync(CurrentPrincipal principal, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, ids, ct))
            .Where(d => d.Value is AuthorizationDecision.Allowed).Select(d => d.Key).ToHashSet();
}

/// <summary><c>GET /api/storage/limits</c>: all the values come from the same snapshot of the settings.</summary>
public sealed class GetStorageLimits(IStorageSettings settings)
{
    public StorageLimits Get()
    {
        var current = settings.Current;
        return new StorageLimits(current.SearchMinChars, current.Zip.MaxFiles, current.Zip.MaxBytes);
    }
}
