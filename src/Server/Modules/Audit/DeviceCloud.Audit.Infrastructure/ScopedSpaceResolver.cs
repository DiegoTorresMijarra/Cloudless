using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Audit.Infrastructure;

/// <summary>
/// Resolves <see cref="IStorageQueries"/> (scoped) for each call, because <see cref="DeviceCloud.Audit.Contracts.IAuditLog"/> is a singleton.
/// Without Storage registered (module on its own, tools) the Space is simply unknown.
/// </summary>
internal sealed class ScopedSpaceResolver(IServiceScopeFactory scopes) : IAuditSpaceResolver
{
    public async Task<Guid?> ResolveSpaceAsync(Guid nodeId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetService<IStorageQueries>();
        return queries is null ? null : await new StorageQueriesSpaceResolver(queries).ResolveSpaceAsync(nodeId, ct);
    }
}
