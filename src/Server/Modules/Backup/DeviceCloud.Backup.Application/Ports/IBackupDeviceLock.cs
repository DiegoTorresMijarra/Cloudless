using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Ports;

/// <summary>
/// The per-Device lock of Backup (backup.md 6.14): serializes the changes that depend on what the Device already has (the limit of Jobs and
/// the uniqueness of the names of the sources). It lasts until the end of the current Backup transaction.
/// </summary>
public interface IBackupDeviceLock
{
    /// <summary>Takes the lock of <paramref name="device"/>; needs the transaction of <see cref="IBackupUnitOfWork"/>.</summary>
    Task AcquireAsync(DeviceId device, CancellationToken ct);
}
