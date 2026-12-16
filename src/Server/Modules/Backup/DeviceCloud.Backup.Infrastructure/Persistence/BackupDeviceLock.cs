using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>
/// The per-Device lock (backup.md 6.14): <c>pg_advisory_xact_lock(class, key)</c> in the two-int form, so it cannot collide with the one-bigint
/// form of Storage (<c>hashtextextended</c>) nor with the session locks of maintenance. The key is a 32-bit FNV-1a hash of the id.
/// </summary>
internal sealed class BackupDeviceLock(BackupDbContext db, IBackupLockHook hook) : IBackupDeviceLock
{
    /// <summary>Class of the Backup locks per Device (first int of the two-int form).</summary>
    public const int BackupDeviceClass = 0x4244_0001;

    public async Task AcquireAsync(DeviceId device, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(AcquireAsync));
        var key = KeyOf(device.Value);
        var moduleClass = BackupDeviceClass;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({moduleClass}, {key})", ct);
        await hook.AfterLockAsync(BackupLockPoints.Device, device.Value.ToString(), ct);
    }

    internal static int KeyOf(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        var hash = 2166136261u;
        foreach (var b in bytes) hash = (hash ^ b) * 16777619u;
        return unchecked((int)hash);
    }
}
