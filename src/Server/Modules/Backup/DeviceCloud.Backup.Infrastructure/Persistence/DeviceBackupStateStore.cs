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
        DateTimeOffset? reportedAt = agent is null ? null : at;
        // One statement: inserts the row or moves it forward when the last write is old enough or the agent changed. No read, so no race between two requests.
        var rows = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO backup.device_backup_states AS s ("DeviceId", "UserId", "LastContactAt", "LastProtocolVersion", "UpdatedAt",
                "AgentProduct", "AgentVersion", "AgentOs", "AgentArch", "AgentReportedAt")
            VALUES ({d}, {u}, {at}, {protocolVersion}, {at},
                {agent?.Product}::text, {agent?.Version}::text, {agent?.Os}::text, {agent?.Arch}::text, {reportedAt}::timestamptz)
            ON CONFLICT ("DeviceId") DO UPDATE SET "UserId" = EXCLUDED."UserId", "LastContactAt" = EXCLUDED."LastContactAt",
                "LastProtocolVersion" = EXCLUDED."LastProtocolVersion", "UpdatedAt" = EXCLUDED."UpdatedAt",
                "AgentProduct" = COALESCE(EXCLUDED."AgentProduct", s."AgentProduct"), "AgentVersion" = COALESCE(EXCLUDED."AgentVersion", s."AgentVersion"),
                "AgentOs" = COALESCE(EXCLUDED."AgentOs", s."AgentOs"), "AgentArch" = COALESCE(EXCLUDED."AgentArch", s."AgentArch"),
                "AgentReportedAt" = COALESCE(EXCLUDED."AgentReportedAt", s."AgentReportedAt")
            WHERE s."LastContactAt" IS NULL OR s."LastContactAt" <= {threshold}
                OR (EXCLUDED."AgentProduct" IS NOT NULL AND (s."AgentProduct", s."AgentVersion", s."AgentOs", s."AgentArch")
                    IS DISTINCT FROM (EXCLUDED."AgentProduct", EXCLUDED."AgentVersion", EXCLUDED."AgentOs", EXCLUDED."AgentArch"))
            """, ct);
        return rows > 0;
    }

    public async Task<bool> RecordRejectionAsync(DeviceId device, UserId user, int? rejectedVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct)
    {
        var (d, u, at, threshold) = (device.Value, user.Value, now.ToUniversalTime(), (now - throttle).ToUniversalTime());
        DateTimeOffset? reportedAt = agent is null ? null : at;
        var rows = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO backup.device_backup_states AS s ("DeviceId", "UserId", "UpdatedAt", "LastProtocolRejectedAt", "LastRejectedProtocolVersion",
                "AgentProduct", "AgentVersion", "AgentOs", "AgentArch", "AgentReportedAt")
            VALUES ({d}, {u}, {at}, {at}, {rejectedVersion}::integer,
                {agent?.Product}::text, {agent?.Version}::text, {agent?.Os}::text, {agent?.Arch}::text, {reportedAt}::timestamptz)
            ON CONFLICT ("DeviceId") DO UPDATE SET "UpdatedAt" = EXCLUDED."UpdatedAt", "LastProtocolRejectedAt" = EXCLUDED."LastProtocolRejectedAt",
                "LastRejectedProtocolVersion" = EXCLUDED."LastRejectedProtocolVersion",
                "AgentProduct" = COALESCE(EXCLUDED."AgentProduct", s."AgentProduct"), "AgentVersion" = COALESCE(EXCLUDED."AgentVersion", s."AgentVersion"),
                "AgentOs" = COALESCE(EXCLUDED."AgentOs", s."AgentOs"), "AgentArch" = COALESCE(EXCLUDED."AgentArch", s."AgentArch"),
                "AgentReportedAt" = COALESCE(EXCLUDED."AgentReportedAt", s."AgentReportedAt")
            WHERE s."LastProtocolRejectedAt" IS NULL OR s."LastProtocolRejectedAt" <= {threshold}
            """, ct);
        return rows > 0;
    }

    public Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct) =>
        db.DeviceStates.AsNoTracking().FirstOrDefaultAsync(s => s.DeviceId == device, ct);
}
