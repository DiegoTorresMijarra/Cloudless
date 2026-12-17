using DeviceCloud.Ingest.Application.Ports;
using Npgsql;

namespace DeviceCloud.Ingest.Infrastructure;

/// <summary>A session advisory lock on a dedicated, unpooled connection: it is released if the process dies (ingest.md 6.7).</summary>
internal sealed class IngestMaintenanceLock(IngestPersistenceOptions options) : IIngestMaintenanceLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(IngestMaintenanceKind kind, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString) { Pooling = false, KeepAlive = 30 };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
            command.Parameters.AddWithValue("key", $"ingest:maintenance:{kind}");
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
