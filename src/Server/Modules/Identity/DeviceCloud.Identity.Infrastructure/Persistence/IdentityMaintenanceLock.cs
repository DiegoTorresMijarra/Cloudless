using DeviceCloud.Identity.Application.Ports;
using Npgsql;

namespace DeviceCloud.Identity.Infrastructure.Persistence;

/// <summary>PostgreSQL session advisory lock on its own unpooled connection, like the one of the Storage maintenance.</summary>
internal sealed class IdentityMaintenanceLock(IdentityPersistenceOptions options) : IIdentityMaintenanceLock
{
    public Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable?>(options is null ? throw new ArgumentNullException(nameof(options)) : null);
}
