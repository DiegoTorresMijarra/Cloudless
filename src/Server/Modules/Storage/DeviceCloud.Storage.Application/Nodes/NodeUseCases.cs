using System.Text;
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
    public const string NodeNotFound = "node_not_found";
    public const string NotAFolder = "not_a_folder";
    public const string InvalidCursor = "invalid_cursor";
    public const string InvalidLimit = "invalid_limit";
    public const string ConfirmationRequired = "confirmation_required";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string NotAFile = "not_a_file";
    public const string VersionNotFound = "version_not_found";
    public const string RangeNotSatisfiable = "range_not_satisfiable";
    public const string BlobMissing = "blob_missing";
    public const string ThumbnailNotAvailable = "thumbnail_not_available";
}

public class NodeException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;

    /// <summary>Extra fields of the Problem Details answer (for example <c>affectedVersions</c> of <c>confirmation_required</c>).</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; init; }
}

public sealed record PathItem(Guid? Id, string? Name)
{
    /// <summary>A run of consecutive ancestors the caller cannot read (storage.md §12.2): no id and no name.</summary>
    public static PathItem Hidden { get; } = new(null, null);

    public bool IsHidden => Id is null;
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
    // Skeleton of issue 0139: not used yet.
    private readonly IAuthorizationQueries _authorizationQueries = authorizationQueries;
    private readonly ICursorProtector _cursors = cursors;

    public Task<NodeView> CreateFolderAsync(CurrentPrincipal principal, Guid parentId, string? name, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(() => CreateFolderCoreAsync(principal, parentId, name, sourceAddress, ct));

    private async Task<NodeView> CreateFolderCoreAsync(CurrentPrincipal principal, Guid parentId, string? name, string? sourceAddress, CancellationToken ct)
    {
        _ = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Write, parentId, sourceAddress, ct);
        var created = await CreateChildFolderAsync(principal, new NodeId(parentId), NodeName.Create(name), sourceAddress, ct);
        return await ViewAsync(created, ct);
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
            var ancestors = (await nodes.GetAncestorsAsync(parentId, token)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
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
            var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            await RequireAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
            return await ViewAsync(node, ct);
        });

    /// <param name="limit">Null: <c>ListPageMaxSize</c>. Above it, it is capped.</param>
    public Task<ChildrenPage> ListChildrenAsync(CurrentPrincipal principal, Guid parentId, int? limit, string? cursor, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            var parent = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            await RequireAsync(principal, NodeActions.Read, parentId, sourceAddress, ct);
            if (parent.Kind == NodeKind.File)
                throw new NodeException(NodeErrorCodes.NotAFolder, "Only a folder has children.");
            var max = settings.Current.ListPageMaxSize;
            if (limit is < 1)
                throw new NodeException(NodeErrorCodes.InvalidLimit, "limit must be at least 1.");
            var page = await nodes.ListChildrenAsync(parent.Id, new ChildrenQuery(Math.Min(limit ?? max, max), DecodeCursor(cursor)), ct);

            var items = new List<ChildView>(page.Items.Count);
            foreach (var item in page.Items)
            {
                var current = item.Kind == NodeKind.File ? await versions.GetCurrentAsync(item.Id, ct) : null;
                items.Add(new ChildView(item.Id.Value, KindOf(item.Kind), item.Name.Value, item.DeviceId?.Value, item.UpdatedAt, CurrentOf(current)));
            }
            return new ChildrenPage(items, page.NextCursor is null ? null : EncodeCursor(page.NextCursor));
        });

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private async Task RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
    }

    private async Task<NodeView> ViewAsync(Node node, CancellationToken ct)
    {
        var path = (await nodes.GetAncestorsAsync(node.Id, ct)).OrderByDescending(a => a.Depth).Select(a => new PathItem(a.Node.Id.Value, a.Node.Name.Value)).ToList();
        var current = node.Kind == NodeKind.File ? await versions.GetCurrentAsync(node.Id, ct) : null;
        var nearest = await overrides.FindNearestOverrideAsync(node.Id, ct);
        var policy = nearest?.Policy
            ?? (await spaces.GetAsync(node.SpaceId, ct))?.Versioning
            ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        return new NodeView(node.Id.Value, node.SpaceId.Value, node.ParentId?.Value, KindOf(node.Kind), node.Name.Value, node.DeviceId?.Value,
            node.State.ToString().ToLowerInvariant(), path, CurrentOf(current), new VersioningView(policy.Enabled, policy.MaxVersions, policy.MaxAgeDays),
            node.CreatedAt, node.UpdatedAt, nearest?.NodeId.Value);
    }

    private static string KindOf(NodeKind kind) => kind.ToString().ToLowerInvariant();

    private static CurrentVersionView? CurrentOf(FileVersion? v) => v is null ? null : new CurrentVersionView(v.Id.Value, v.Size, v.SourceMTime, v.UploadedAt);

    /// <summary>The cursor is the opaque form (base64url) of the normalized name of the last item; names are unique among active siblings, so it is a total order.</summary>
    private static string EncodeCursor(string normalizedName) => Convert.ToBase64String(Encoding.UTF8.GetBytes(normalizedName)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private const int MaxCursorLength = 255;

    private static string? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
            return null;
        string decoded;
        try
        {
            var s = cursor.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(s));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new NodeException(NodeErrorCodes.InvalidCursor, "The cursor is not valid.");
        }
        // A cursor we issued is the normalized name of a Node: anything else (control characters, too long, not normalized) is not ours.
        if (decoded.Length > MaxCursorLength || decoded.Any(c => c <= '\u001F' || c == '\u007F') || decoded != NodeName.Normalize(decoded))
            throw new NodeException(NodeErrorCodes.InvalidCursor, "The cursor is not valid.");
        return decoded;
    }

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
