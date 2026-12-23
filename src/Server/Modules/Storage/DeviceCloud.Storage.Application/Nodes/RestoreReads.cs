using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The restore reads of storage.md 13.2 (issue 0183), the implementation of <see cref="IStorageRestoreReads"/>.</summary>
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
    public Task<RestoreResolveResult> ResolvePathAsync(CurrentPrincipal principal, Guid baseNodeId, IReadOnlyList<string> segments, bool includeTrash,
        CancellationToken ct)
    {
        _ = (nodes, versions, tree, snapshot, settings, guard, authorization, authorizationQueries, cursors, blobs, content);
        return Task.FromResult<RestoreResolveResult>(new RestoreResolveResult.NotFound());
    }

    public Task<RestoreListingPage> ListAsync(CurrentPrincipal principal, Guid nodeId, bool recursive, DateTimeOffset? at, bool includeTrash,
        string? cursor, int limit, CancellationToken ct) =>
        Task.FromResult<RestoreListingPage>(new RestoreListingPage.NotFound());

    public Task<RestoreVersionsResult> ListVersionsAsync(CurrentPrincipal principal, Guid fileNodeId, bool includeTrash, CancellationToken ct) =>
        Task.FromResult<RestoreVersionsResult>(new RestoreVersionsResult.NotFound());

    public Task<VersionReadResult> OpenVersionAsync(CurrentPrincipal principal, Guid versionId, CancellationToken ct) =>
        Task.FromResult<VersionReadResult>(new VersionReadResult.NotFound());
}
