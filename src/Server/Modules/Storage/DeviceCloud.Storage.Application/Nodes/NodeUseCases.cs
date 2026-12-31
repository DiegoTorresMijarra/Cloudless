using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Authorization.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Failures of the Node use cases that are not domain rules. <see cref="StorageDomainException"/> is translated to this type so adapters map one type.</summary>
public static class NodeErrorCodes
{
    /// <summary>A move by <c>storage.move_node</c> never leaves the Space (mcp.md 4.2).</summary>
    public const string CrossSpaceMoveNotAllowed = "cross_space_move_not_allowed";
    public const string NodeNotFound = "node_not_found";
    public const string NotAFolder = "not_a_folder";
    public const string InvalidCursor = "invalid_cursor";
    public const string InvalidLimit = "invalid_limit";
    public const string SearchQueryTooShort = "search_query_too_short";
    public const string SearchQueryTooLong = "search_query_too_long";
    public const string ConfirmationRequired = "confirmation_required";
    public const string ContentTooLarge = "content_too_large";
    public const string DeviceRootReadOnlyForAi = "device_root_read_only_for_ai";
    public const string BlobUnavailable = "blob_unavailable";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string NotAFile = "not_a_file";
    public const string VersionNotFound = "version_not_found";
    public const string RangeNotSatisfiable = "range_not_satisfiable";
    public const string ContentTicketInvalid = "content_ticket_invalid";
    public const string BlobMissing = "blob_missing";
    public const string ThumbnailNotAvailable = "thumbnail_not_available";
    public const string ZipTooLarge = "zip_too_large";
    public const string ZipScanLimitExceeded = "zip_scan_limit_exceeded";
    public const string TooManyZipDownloads = "too_many_zip_downloads";
    public const string NotText = "not_text";
    public const string OffsetOutOfRange = "offset_out_of_range";
    public const string VersionChanged = "version_changed";
}

public class NodeException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;

    /// <summary>Extra fields of the Problem Details answer (for example <c>affectedVersions</c> of <c>confirmation_required</c>).</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; init; }
}

/// <summary>Lets an inbound adapter read the code of a refusal without depending on the domain.</summary>
public static class StorageRefusal
{
    /// <returns>The code of a refusal of a use case or of a domain rule, or <c>null</c> for any other failure.</returns>
    public static string? CodeOf(Exception e) => e switch
    {
        NodeException refused => refused.Code,
        StorageDomainException broken => broken.Code,
        _ => null,
    };
}

public sealed record PathItem(Guid? Id, string? Name)
{
    /// <summary>A run of consecutive ancestors the caller cannot read (storage.md §12.2): no id and no name.</summary>
    public static PathItem Hidden { get; } = new(null, null);

    public bool IsHidden => Id is null;

    /// <summary>Adds the next ancestor of a path, from the top down; consecutive hidden ones collapse into one <see cref="Hidden"/>.</summary>
    internal static void Append(List<PathItem> path, bool readable, Guid id, string name)
    {
        if (readable)
            path.Add(new PathItem(id, name));
        else if (path.Count == 0 || !path[^1].IsHidden)
            path.Add(Hidden);
    }
}

/// <summary>Summary of the current Version of a <c>File</c> (storage.md 9.2).</summary>
public sealed record CurrentVersionView(Guid VersionId, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt);

/// <summary>
/// A Node as the adapters see it (no Domain types). <c>Kind</c> is <c>folder</c>, <c>file</c> or <c>deviceroot</c>; <c>State</c> is <c>active</c> or
/// <c>trashed</c>. <c>Path</c> goes from the root of the Space to the Node itself.
/// </summary>
public sealed record NodeView(
    Guid Id, Guid SpaceId, Guid? ParentId, string Kind, string Name, Guid? DeviceId, string State, IReadOnlyList<PathItem> Path,
    CurrentVersionView? Current, VersioningView EffectiveVersioning, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    Guid? InheritedFromNodeId = null);

public sealed record ChildView(Guid Id, string Kind, string Name, Guid? DeviceId, DateTimeOffset UpdatedAt, CurrentVersionView? Current);

public sealed record ChildrenPage(IReadOnlyList<ChildView> Items, string? NextCursor);

/// <summary>
/// Create folders, list children and read a Node with its path (issue 0052, storage.md 5.2, 6.4, 9.2). Creating takes <c>write</c> on the parent
/// and follows the lock protocol of section 6.4 (<see cref="INodeRepository.LockParentForInsertAsync"/>); reading takes <c>read</c>.
/// </summary>
public sealed class NodeUseCases(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuthorizationQueries authorizationQueries,
    ICursorProtector cursors,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public Task<NodeView> CreateFolderAsync(CurrentPrincipal principal, Guid parentId, string? name, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(() => CreateFolderCoreAsync(principal, parentId, name, sourceAddress, ct));

    private async Task<NodeView> CreateFolderCoreAsync(CurrentPrincipal principal, Guid parentId, string? name, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        _ = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var basis = await RequireAsync(principal, NodeActions.Write, parentId, sourceAddress, ct);
        var created = await CreateChildFolderAsync(principal, new NodeId(parentId), NodeName.Create(name), sourceAddress, ct);
        return await ViewAsync(principal, created, basis, ct);
    }

    /// <summary>
    /// One transaction: shared lock on the parent (re-checking it is still active), then the insert. Shared by <c>CreateFolder</c> and the path
    /// of the ingestion facade. Fails with <c>name_conflict</c> if an active child has the same normalized name.
    /// </summary>
    internal async Task<Node> CreateChildFolderAsync(CurrentPrincipal principal, NodeId parentId, NodeName name, string? sourceAddress, CancellationToken ct)
    {
        var node = await unitOfWork.ExecuteAsync(async token =>
        {
            var parent = await nodes.LockParentForInsertAsync(parentId, token) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var chain = await nodes.GetAncestorsAsync(parentId, token);
            // Q159: the copy of a Device is read-only for an AI (mcp.md 4), decided here under the lock of the parent.
            if (WriteInlineFile.IsAi(principal) && chain.Any(a => a.Node.Kind == NodeKind.DeviceRoot))
                throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);
            var ancestors = chain.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
            var child = Node.CreateChild(NodeId.New(), NodeKind.Folder, name, parent, ancestors, settings.Current.MaxNodeDepth, null, time.GetUtcNow());
            await nodes.AddAsync(child, token);
            return child;
        }, ct);

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.NodeCreated,
            AuditOutcome.Succeeded, node.Id.Value, null,
            new Dictionary<string, string> { ["name"] = node.Name.Value, ["kind"] = "folder", ["spaceId"] = node.SpaceId.Value.ToString(), ["parentId"] = parentId.Value.ToString() }, sourceAddress), ct);
        await events.PublishAsync(new NodeCreated(node.Id.Value, node.SpaceId.Value, parentId.Value, "folder"), ct);
        return node;
    }

    public Task<NodeView> GetAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var basis = await RequireAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
            return await ViewAsync(principal, node, basis, ct);
        });

    /// <param name="limit">Null: <c>ListPageMaxSize</c>. Above it, it is capped.</param>
    public Task<ChildrenPage> ListChildrenAsync(CurrentPrincipal principal, Guid parentId, int? limit, string? cursor, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var parent = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var basis = await RequireAsync(principal, NodeActions.Read, parentId, sourceAddress, ct);
            if (parent.Kind == NodeKind.File)
                throw new NodeException(NodeErrorCodes.NotAFolder, "Only a folder has children.");
            var current = settings.Current;
            if (limit is < 1)
                throw new NodeException(NodeErrorCodes.InvalidLimit, "limit must be at least 1.");
            var size = Math.Min(limit ?? current.ListPageMaxSize, current.ListPageMaxSize);
            var query = parent.Id.Value.ToString("D");
            var position = DecodeCursor(principal, query, cursor);

            // A decision that covers the Space covers every child of a folder that can be read: nothing to filter (storage.md 12.2).
            var (visible, next) = basis is DecisionBasis.Owner or DecisionBasis.Superadmin or DecisionBasis.AdminAssignment
                ? await ReadPageAsync(parent.Id, size, position, ct)
                : await ReadFilteredPageAsync(principal, parent.Id, size, current.ListFilterMaxScan, position, ct);

            var currentVersions = await versions.GetCurrentManyAsync(visible.Where(i => i.Kind == NodeKind.File).Select(i => i.Id).ToList(), ct);
            var items = new List<ChildView>(visible.Count);
            foreach (var item in visible)
            {
                var version = currentVersions.GetValueOrDefault(item.Id);
                items.Add(new ChildView(item.Id.Value, KindOf(item.Kind), item.Name.Value, item.DeviceId?.Value, item.UpdatedAt, CurrentOf(version)));
            }
            return new ChildrenPage(items, next is null ? null : cursors.Protect(CursorPurpose.Children, principal.UserId, query, next, current.CursorLifetime));
        });

    private async Task<(IReadOnlyList<NodeListItem> Items, string? Next)> ReadPageAsync(NodeId parentId, int size, string? position, CancellationToken ct)
    {
        var page = await nodes.ListChildrenAsync(parentId, new ChildrenQuery(size, position), ct);
        return (page.Items, page.NextCursor);
    }

    /// <summary>The children the principal can read, scanning at most <paramref name="maxScan"/> (<see cref="ReadFilteredScan"/>).</summary>
    private async Task<(IReadOnlyList<NodeListItem> Items, string? Next)> ReadFilteredPageAsync(
        CurrentPrincipal principal, NodeId parentId, int size, int maxScan, string? position, CancellationToken ct)
    {
        var page = await ReadFilteredScan.ScanAsync(
            (take, after, token) => nodes.ListChildrenAsync(parentId, new ChildrenQuery(take, after), token),
            item => NodeName.Normalize(item.Name.Value), item => item.Id.Value,
            (ids, token) => ReadableAsync(principal, ids, token), size, maxScan, position, ct);
        return (page.Items, page.NextCursor);
    }

    private async Task<HashSet<Guid>> ReadableAsync(CurrentPrincipal principal, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, ids, ct))
            .Where(d => d.Value is AuthorizationDecision.Allowed).Select(d => d.Key).ToHashSet();

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private async Task<DecisionBasis?> RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        return access.Basis;
    }

    /// <summary>The Node, which the principal can read; of its ancestors, only what the principal can read too.</summary>
    private async Task<NodeView> ViewAsync(CurrentPrincipal principal, Node node, DecisionBasis? basis, CancellationToken ct)
    {
        var chain = (await nodes.GetAncestorsAsync(node.Id, ct)).OrderByDescending(a => a.Depth).ToList();
        var ancestorIds = chain.Where(a => a.Depth > 0).Select(a => a.Node.Id.Value).ToList();
        var readable = NodeAccessGuard.CoversAncestors(basis) ? ancestorIds.ToHashSet()
            : ancestorIds.Count == 0 ? [] : await ReadableAsync(principal, ancestorIds, ct);
        readable.Add(node.Id.Value);

        var path = new List<PathItem>(chain.Count);
        foreach (var ancestor in chain)
        {
            PathItem.Append(path, readable.Contains(ancestor.Node.Id.Value), ancestor.Node.Id.Value, ancestor.Node.Name.Value);
        }
        Guid? Visible(NodeId? id) => id is { } x && readable.Contains(x.Value) ? x.Value : null;

        var current = node.Kind == NodeKind.File ? await versions.GetCurrentAsync(node.Id, ct) : null;
        var nearest = await overrides.FindNearestOverrideAsync(node.Id, ct);
        var policy = nearest?.Policy
            ?? (await spaces.GetAsync(node.SpaceId, ct))?.Versioning
            ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        return new NodeView(node.Id.Value, node.SpaceId.Value, Visible(node.ParentId), KindOf(node.Kind), node.Name.Value, node.DeviceId?.Value,
            node.State.ToString().ToLowerInvariant(), path, CurrentOf(current), new VersioningView(policy.Enabled, policy.MaxVersions, policy.MaxAgeDays),
            node.CreatedAt, node.UpdatedAt, Visible(nearest?.NodeId));
    }

    private static string KindOf(NodeKind kind) => kind.ToString().ToLowerInvariant();

    private static CurrentVersionView? CurrentOf(FileVersion? v) => v is null ? null : new CurrentVersionView(v.Id.Value, v.Size, v.SourceMTime, v.UploadedAt);

    private string? DecodeCursor(CurrentPrincipal principal, string query, string? cursor) =>
        string.IsNullOrEmpty(cursor)
            ? null
            : cursors.Unprotect(CursorPurpose.Children, principal.UserId, query, cursor)
                ?? throw new NodeException(NodeErrorCodes.InvalidCursor, "The cursor is not valid.");

    internal static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (StorageDomainException e)
        {
            throw new NodeException(e.Code, e.Message);
        }
    }
}
