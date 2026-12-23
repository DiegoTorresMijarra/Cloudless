using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class DeviceBackupStateStore(BackupDbContext db) : IDeviceBackupStateStore
{
    public async Task<IReadOnlyList<DeviceBackupState>> ListAsync(CancellationToken ct) => await db.DeviceStates.AsNoTracking().ToListAsync(ct);

    public async Task<bool> TouchAsync(DeviceId device, UserId user, int protocolVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct)
    {
        var (d, u, at, threshold) = (device.Value, user.Value, now.ToUniversalTime(), (now - throttle).ToUniversalTime());
        // One statement: inserts the row or, when the last write is old enough, moves it forward. No read, so no race between two requests.
        var rows = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO backup.device_backup_states ("DeviceId", "UserId", "LastContactAt", "LastProtocolVersion", "UpdatedAt")
            VALUES ({d}, {u}, {at}, {protocolVersion}, {at})
            ON CONFLICT ("DeviceId") DO UPDATE SET "UserId" = EXCLUDED."UserId", "LastContactAt" = EXCLUDED."LastContactAt",
                "LastProtocolVersion" = EXCLUDED."LastProtocolVersion", "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE backup.device_backup_states."LastContactAt" <= {threshold}
            """, ct);
        return rows > 0;
    }

    public Task<bool> RecordRejectionAsync(DeviceId device, UserId user, int? rejectedVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct) =>
        Task.FromResult(false);

    public Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct) =>
        db.DeviceStates.AsNoTracking().FirstOrDefaultAsync(s => s.DeviceId == device, ct);
}
