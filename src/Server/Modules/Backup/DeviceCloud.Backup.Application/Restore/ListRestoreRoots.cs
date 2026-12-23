using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

public sealed class ListRestoreRoots(RestoreAccess access, IStorageQueries storage)
{
    public Task<JobOutcome<IReadOnlyList<RestoreRootView>>> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        Skeleton<IReadOnlyList<RestoreRootView>>();

    private Task<JobOutcome<T>> Skeleton<T>()
    {
        _ = (access, storage);
        return Task.FromResult(JobOutcome.Fail<T>("not_implemented"));
    }
}
