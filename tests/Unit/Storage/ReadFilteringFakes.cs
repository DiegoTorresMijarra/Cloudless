using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary><see cref="IAuthorizationQueries"/> where every Node is readable except the listed ones; counts what is evaluated in batch.</summary>
internal sealed class FakeReadQueries : IAuthorizationQueries, IAuthorizationService
{
    /// <summary>Basis of the single decisions of <see cref="AuthorizeAsync"/>.</summary>
    public DecisionBasis Basis { get; set; } = DecisionBasis.Acl;

    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
        Task.FromResult(action == "read" && Unreadable.Contains(nodeId)
            ? (AuthorizationDecision)new AuthorizationDecision.Denied(DenialReason.NotPermitted)
            : new AuthorizationDecision.Allowed(false) { Basis = Basis });

    public static FakeReadQueries AllowAll => new();

    public HashSet<Guid> Unreadable { get; } = [];

    /// <summary>Every Node id evaluated with <see cref="AuthorizeManyAsync"/>, in order.</summary>
    public List<Guid> Evaluated { get; } = [];

    public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        Evaluated.AddRange(nodeIds);
        IReadOnlyDictionary<Guid, AuthorizationDecision> result = nodeIds.ToDictionary(id => id, id => Unreadable.Contains(id)
            ? (AuthorizationDecision)new AuthorizationDecision.Denied(DenialReason.NotPermitted)
            : new AuthorizationDecision.Allowed(false) { Basis = DecisionBasis.Acl });
        return Task.FromResult(result);
    }
}

/// <summary>Transparent cursors: the position in clear after the key, so a use case test can see where the next page starts.</summary>
internal sealed class FakeCursorProtector : ICursorProtector
{
    public string Protect(CursorPurpose purpose, Guid userId, string query, string position, TimeSpan lifetime) =>
        $"{purpose}/{userId:N}/{query}/{position}";

    public string? Unprotect(CursorPurpose purpose, Guid userId, string query, string cursor)
    {
        var prefix = $"{purpose}/{userId:N}/{query}/";
        return cursor.StartsWith(prefix, StringComparison.Ordinal) ? cursor[prefix.Length..] : null;
    }
}
