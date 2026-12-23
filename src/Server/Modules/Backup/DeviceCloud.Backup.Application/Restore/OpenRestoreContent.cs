using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0185: the content of a Version of a File that hangs from a DeviceRoot of the Device.</summary>
public sealed class OpenRestoreContent(RestoreAccess access, JobSupport support, IStorageRestoreReads reads, IStorageQueries storage,
    RestoreDownloadGate gate, IAuditLog audit)
{
    public Task<RestoreContentOutcome> ExecuteAsync(CurrentPrincipal principal, Guid versionId, RestoreByteRange? range, string? sourceAddress,
        CancellationToken ct)
    {
        _ = (access, support, reads, storage, gate, audit);
        return Task.FromResult(new RestoreContentOutcome(null, "not_implemented"));
    }
}
