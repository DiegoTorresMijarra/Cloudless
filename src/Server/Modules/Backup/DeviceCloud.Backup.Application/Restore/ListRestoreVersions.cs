using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

public sealed class ListRestoreVersions(RestoreAccess access, IStorageRestoreReads reads, IStorageQueries storage)
{
    public Task<JobOutcome<RestoreFileVersionsView>> ExecuteAsync(CurrentPrincipal principal, Guid nodeId, bool includeTrash, string? sourceAddress, CancellationToken ct) =>
        Skeleton<RestoreFileVersionsView>();

    private Task<JobOutcome<T>> Skeleton<T>()
    {
        _ = (access, reads, storage);
        return Task.FromResult(JobOutcome.Fail<T>("not_implemented"));
    }
}
