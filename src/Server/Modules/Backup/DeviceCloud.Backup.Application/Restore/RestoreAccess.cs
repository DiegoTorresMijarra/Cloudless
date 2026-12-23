using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0184: the check every restore read starts with.</summary>
public sealed class RestoreAccess(JobSupport support, IStorageQueries storage)
{
    public object Skeleton() => (support, storage);
}
