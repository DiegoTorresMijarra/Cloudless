using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>One statement per write: the version in the WHERE (or ON CONFLICT DO NOTHING for the first row) is the compare-and-swap.</summary>
internal sealed class DeviceBackupSettingsStore(BackupDbContext db) : IDeviceBackupSettingsStore
{
    public Task<DeviceBackupSettings?> GetAsync(DeviceId device, CancellationToken ct) =>
        db.DeviceBackupSettings.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == device, ct);

    public async Task<bool> TrySaveAsync(DeviceBackupSettings next, int expectedVersion, CancellationToken ct)
    {
        if (expectedVersion > 0)
            return await db.DeviceBackupSettings.Where(x => x.DeviceId == next.DeviceId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.UploadBandwidthLimitBytesPerSecond, next.UploadBandwidthLimitBytesPerSecond)
                    .SetProperty(x => x.Version, next.Version)
                    .SetProperty(x => x.UpdatedAt, next.UpdatedAt)
                    .SetProperty(x => x.UpdatedByUserId, next.UpdatedByUserId), ct) == 1;

        var limit = next.UploadBandwidthLimitBytesPerSecond;
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO backup.device_backup_settings ("DeviceId", "UserId", "UploadBandwidthLimitBytesPerSecond", "Version", "UpdatedAt", "UpdatedByUserId")
            VALUES ({next.DeviceId.Value}, {next.UserId.Value}, {limit}::bigint, {next.Version}, {next.UpdatedAt}, {next.UpdatedByUserId.Value})
            ON CONFLICT ("DeviceId") DO NOTHING
            """, ct) == 1;
    }
}
