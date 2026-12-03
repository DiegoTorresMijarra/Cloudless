using System.Text.Json;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// <c>maintenance_runs</c> (storage.md 2.1). Every write is a single statement outside any business transaction: the table has no contention
/// (level 6 of 6.4) and a run is visible while it is still running.
/// </summary>
internal sealed class MaintenanceRunRepository(StorageDbContext db) : IMaintenanceRunRepository
{
    /// <summary>The failure code of a row whose process died (<see cref="FailInterruptedAsync"/>).</summary>
    public const string InterruptedCode = "interrupted";

    public async Task<MaintenanceRun> StartAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct)
    {
        var row = new MaintenanceRunRow { Id = Guid.NewGuid(), Kind = kind, StartedAt = at.ToUniversalTime(), Status = MaintenanceStatus.Running };
        db.MaintenanceRuns.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
        return ToDomain(row);
    }

    public async Task CompleteAsync(Guid id, MaintenanceStatus status, IReadOnlyDictionary<string, long> stats, string? errorCode, DateTimeOffset at, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(stats);
        var finished = at.ToUniversalTime();
        var statusName = status.ToString();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.maintenance_runs SET "Status" = {statusName}, "Stats" = {json}::jsonb, "ErrorCode" = {errorCode}, "FinishedAt" = {finished}
            WHERE "Id" = {id}
            """, ct);
    }

    public async Task<int> FailInterruptedAsync(MaintenanceKind kind, DateTimeOffset at, CancellationToken ct)
    {
        var finished = at.ToUniversalTime();
        var kindName = kind.ToString();
        return await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.maintenance_runs SET "Status" = 'Failed', "ErrorCode" = {InterruptedCode}, "FinishedAt" = {finished}
            WHERE "Kind" = {kindName} AND "Status" = 'Running'
            """, ct);
    }

    public async Task<MaintenanceRun?> GetAsync(Guid id, CancellationToken ct) =>
        (await db.MaintenanceRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct)) is { } row ? ToDomain(row) : null;

    public async Task<IReadOnlyList<MaintenanceRun>> ListAsync(MaintenanceKind? kind, int limit, CancellationToken ct)
    {
        var query = db.MaintenanceRuns.AsNoTracking();
        if (kind is { } k)
            query = query.Where(r => r.Kind == k);
        return (await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(limit).ToListAsync(ct)).Select(ToDomain).ToList();
    }

    private static MaintenanceRun ToDomain(MaintenanceRunRow r) =>
        new(r.Id, r.Kind, r.StartedAt, r.FinishedAt, r.Status,
            JsonSerializer.Deserialize<Dictionary<string, long>>(r.Stats) ?? new Dictionary<string, long>(), r.ErrorCode);
}

/// <summary>
/// <see cref="IMaintenanceLock"/> with <c>pg_try_advisory_lock</c> (a session lock) on a connection of its own, opened outside the pool with
/// <c>Pooling=false</c> and a TCP keepalive: closing it releases the lock, and a pool reset can never release it behind the back of a running job. If the process dies the
/// server drops the connection and with it the lock.
/// </summary>
internal sealed class MaintenanceLock(StoragePersistenceOptions options) : IMaintenanceLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(MaintenanceKind kind, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString) { Pooling = false, KeepAlive = 30 };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
            command.Parameters.AddWithValue("key", $"storage:maintenance:{kind}");
            var acquired = (bool)(await command.ExecuteScalarAsync(ct))!;
            if (acquired)
                return new Handle(connection);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        await connection.DisposeAsync();
        return null;
    }

    private sealed class Handle(NpgsqlConnection connection) : IMaintenanceLockHandle
    {
        /// <summary>A round trip on the lock connection: if it died, so did the session lock.</summary>
        public async Task<bool> IsHeldAsync(CancellationToken ct)
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync(ct);
                return true;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or System.IO.IOException)
            {
                return false;
            }
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
