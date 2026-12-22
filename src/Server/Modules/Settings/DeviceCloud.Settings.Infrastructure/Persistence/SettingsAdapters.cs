using DeviceCloud.Settings.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Settings.Infrastructure.Persistence;

public sealed class SettingRepository(SettingsDbContext db) : ISettingRepository
{
    public async Task<IReadOnlyList<SettingRecord>> ListAsync(CancellationToken ct) =>
        await db.Settings.AsNoTracking().OrderBy(s => s.Key).ToListAsync(ct);

    public Task<SettingRecord?> GetAsync(string key, CancellationToken ct) =>
        db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);

    public async Task<bool> InsertIfMissingAsync(SettingRecord record, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO settings."Setting" ("Key", "ValueJson", "Source", "SeededValueJson", "UpdatedAt", "UpdatedByUserId", "Version")
            VALUES ({record.Key}, {record.ValueJson}::jsonb, {record.Source.ToString()}, {record.SeededValueJson}::jsonb,
                    {record.UpdatedAt}, {record.UpdatedByUserId}, {record.Version})
            ON CONFLICT ("Key") DO NOTHING
            """, ct) == 1;

    public async Task<bool> UpdateIfVersionAsync(SettingRecord record, int expectedVersion, CancellationToken ct) =>
        await db.Settings
            .Where(s => s.Key == record.Key && s.Version == expectedVersion)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ValueJson, record.ValueJson)
                .SetProperty(s => s.Source, record.Source)
                .SetProperty(s => s.SeededValueJson, record.SeededValueJson)
                .SetProperty(s => s.UpdatedAt, record.UpdatedAt)
                .SetProperty(s => s.UpdatedByUserId, record.UpdatedByUserId)
                .SetProperty(s => s.Version, record.Version), ct) == 1;
}

/// <summary>Transaction-scoped advisory lock: edits are rare, so all of them are serialized (settings.md 7.2).</summary>
public sealed class SettingsEditLock(SettingsDbContext db) : ISettingsEditLock
{
    private const int LockClass = 0x5345_0001;

    public async Task<IAsyncDisposable> AcquireAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The settings edit lock is taken inside a unit of work.");
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockClass}, 0)", ct);
        return new Released();
    }

    // PostgreSQL releases it when the transaction ends.
    private sealed class Released : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class SettingsUnitOfWork(SettingsDbContext db) : ISettingsUnitOfWork
{
    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await work(ct);
        await transaction.CommitAsync(ct);
        return result;
    }
}
