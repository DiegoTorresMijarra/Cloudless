using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DeviceCloud.Api.Storage;

/// <summary>The Node of the last denial of the request: the one the <c>404</c> rule has to ask about (a move has a source and a destination).</summary>
public sealed class DeniedNodeTracker
{
    public Guid? NodeId { get; set; }
}

/// <summary>
/// Notes every denial in <see cref="DeniedNodeTracker"/>; the decision is the one of <paramref name="inner"/>. It also answers the queries of
/// <paramref name="inner"/>, as both ports are implemented by the same class (authorization.md 3.2).
/// </summary>
internal sealed class DeniedNodeTrackingAuthorizationService(IAuthorizationService inner, DeniedNodeTracker tracker) : IAuthorizationService, IAuthorizationQueries
{
    public async Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        var decision = await inner.AuthorizeAsync(principal, action, nodeId, ct);
        if (decision is AuthorizationDecision.Denied)
            tracker.NodeId = nodeId;
        return decision;
    }

    public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        ((IAuthorizationQueries)inner).GetEffectiveActionsAsync(principal, nodeId, ct);

    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) =>
        ((IAuthorizationQueries)inner).GetNewReadersAsync(nodeId, destParentId, maxCandidates, ct);

    public Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) =>
        ((IAuthorizationQueries)inner).AuthorizeManyAsync(principal, action, nodeIds, ct);
}

/// <summary>
/// The translator of denials of <c>DeviceCloud.Api</c> (Q90, storage.md §12.2, authorization.md §14.2 bis): every route that receives the id of a
/// Node or of a Space ends with <see cref="HideUnreadable{TBuilder}"/>.
/// </summary>
public static class UnreadableNodes
{
    /// <summary>Registers the tracking of denials around the registered <see cref="IAuthorizationService"/>. Call it after the Authorization module.</summary>
    public static IServiceCollection AddDeniedNodeTracking(this IServiceCollection services)
    {
        var registered = services.LastOrDefault(d => d.ServiceType == typeof(IAuthorizationService));
        if (registered is null)
            return services;
        services.TryAddScoped<DeniedNodeTracker>();
        services.Replace(ServiceDescriptor.Describe(typeof(IAuthorizationService), provider => new DeniedNodeTrackingAuthorizationService(
            (IAuthorizationService)(registered.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.GetServiceOrCreateInstance(provider, registered.ImplementationType!)),
            provider.GetRequiredService<DeniedNodeTracker>()), registered.Lifetime));
        return services;
    }

    /// <summary>
    /// Answers <paramref name="notFoundCode"/>, as for an id that does not exist, when the route answered <c>node_action_denied</c> and the caller cannot
    /// read the Node of that denial (the one of <paramref name="routeKey"/> when the use case did not ask <see cref="IAuthorizationService"/>).
    /// A route that does not take the id of a Node passes a null <paramref name="routeKey"/>: a denial that names no Node is then the same
    /// <paramref name="notFoundCode"/>, as there is nothing to ask about.
    /// </summary>
    public static TBuilder HideUnreadable<TBuilder>(this TBuilder builder, string? routeKey = "id", string notFoundCode = "node_not_found")
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            if (result is not ProblemHttpResult problem || problem.ProblemDetails.Extensions.TryGetValue("code", out var code) is false
                || code as string != ReadDenialRule.DeniedCode)
                return result;

            var http = context.HttpContext;
            var services = http.RequestServices;
            var tracked = services.GetService<DeniedNodeTracker>()?.NodeId;
            if (tracked is null && routeKey is null)
                return StorageProblemResults.From(notFoundCode);
            var node = tracked ?? Guid.Parse((string)http.Request.RouteValues[routeKey!]!);
            var translated = await ReadDenialRule.TranslateAsync(ReadDenialRule.DeniedCode, services.GetRequiredService<ICurrentPrincipalAccessor>().Current!,
                node, notFoundCode, services.GetRequiredService<IAuthorizationService>(), http.RequestAborted);
            return translated == ReadDenialRule.DeniedCode ? result : StorageProblemResults.From(translated);
        });
        return builder;
    }
}
