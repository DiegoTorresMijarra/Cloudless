using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// <see cref="IAuthorizationQueries"/> for the fixtures that fake <see cref="IAuthorizationService"/> (issue 0139): the batch form answers
/// what the registered service answers for each Node.
/// </summary>
internal sealed class QueriesOverService(IAuthorizationService authorization) : IAuthorizationQueries
{
    public static void Register(IServiceCollection services) =>
        services.AddScoped<IAuthorizationQueries>(sp => new QueriesOverService(sp.GetRequiredService<IAuthorizationService>()));

    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) => ((IAuthorizationQueries)authorization).GetNewReadersAsync(nodeId, destParentId, maxCandidates, ct);

    public async Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, AuthorizationDecision>();
        foreach (var id in nodeIds)
            result[id] = await authorization.AuthorizeAsync(principal, action, id, ct);
        return result;
    }

    public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        throw new NotSupportedException();
}
