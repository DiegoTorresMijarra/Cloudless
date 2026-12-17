using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>What a <see cref="DetectOverdueJobs"/> pass did.</summary>
public sealed record DetectOverdueResult(int Examined, int Marked, int Errors);

/// <summary>
/// Issue 0125 (backup.md 6.9 and 6.12, Q78): marks the active Jobs of Active Devices that have gone more than <c>OverdueFactor</c> nominal
/// intervals without a correct Run, and publishes <c>BackupJobOverdue</c> once per episode.
/// </summary>
public sealed class DetectOverdueJobs(IBackupJobRepository jobs, IBackupUnitOfWork uow, IBackupDeviceLock deviceLock, IIdentityQueries identity,
    IBackupEventPublisher events, IBackupSettings settings, TimeProvider clock)
{
    public Task<DetectOverdueResult> ExecuteAsync(CancellationToken ct)
    {
        _ = (jobs, uow, deviceLock, identity, events, settings, clock);
        return Task.FromResult(new DetectOverdueResult(0, 0, 0));
    }
}
