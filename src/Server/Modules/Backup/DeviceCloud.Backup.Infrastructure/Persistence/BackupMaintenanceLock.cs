using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Npgsql;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>A session advisory lock on a dedicated, unpooled connection: it is released if the process dies (backup.md 6.14).</summary>
internal sealed class BackupMaintenanceLock(BackupPersistenceOptions options) : IBackupMaintenanceLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(BackupMaintenanceKind kind, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString) { Pooling = false, KeepAlive = 30 };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
            command.Parameters.AddWithValue("key", $"backup:maintenance:{kind}");
            if ((bool)(await command.ExecuteScalarAsync(ct))!)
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

    private sealed class Handle(NpgsqlConnection connection) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
