using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Backup.Application.Settings;

namespace DeviceCloud.Backup.Application.Restore;

public sealed class ListRestoreEntries(RestoreAccess access, IStorageRestoreReads reads, IStorageIngestion ingestion, IBackupSettings settings, TimeProvider clock, IStorageQueries storage)
{
    public Task<JobOutcome<RestoreListingView>> ExecuteAsync(CurrentPrincipal principal, RestoreListingQuery query, string? sourceAddress, CancellationToken ct) =>
        Skeleton<RestoreListingView>();

    private Task<JobOutcome<T>> Skeleton<T>()
    {
        _ = (access, reads, ingestion, settings, clock, storage);
        return Task.FromResult(JobOutcome.Fail<T>("not_implemented"));
    }
}
