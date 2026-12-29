using DeviceCloud.Identity.Application.Ports;
using Npgsql;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

/// <summary>PostgreSQL session advisory lock on its own unpooled connection, like the one of the Storage maintenance.</summary>
internal sealed class IdentityMaintenanceLock(IdentityPersistenceOptions options) : IIdentityMaintenanceLock
{
    private const string Key = "identity:maintenance:reauth-proofs";

    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct)
    {
        // Unpooled so closing the connection releases the lock; keep-alive so it is not dropped as idle while the pass runs.
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(options.ConnectionString) { Pooling = false, KeepAlive = 30 }.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
            command.Parameters.AddWithValue("key", Key);
            if ((bool)(await command.ExecuteScalarAsync(ct))!)
                return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }
}
