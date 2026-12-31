using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>
/// What the backup reads ask of an AI credential (backup.md 17.1): it reads only what its user owns and only where it can read the DeviceRoot; it is
/// never a manager and never gets a client path.
/// </summary>
internal static class AiAccess
{
    /// <summary>A Token of kind <c>ai</c> or an OAuth session. An ApiKey is not one.</summary>
    public static bool IsAi(CurrentPrincipal principal) =>
        principal is { Type: PrincipalType.Token, TokenKind: TokenCredentialKind.Ai }
        || principal is { Type: PrincipalType.User, SessionKind: SessionKind.OAuthClient };

    /// <summary>The DeviceRoots among <paramref name="roots"/> that the principal can read, with one authorization decision for all of them.</summary>
    public static async Task<HashSet<Guid>> ReadableRootsAsync(IAuthorizationQueries authorization, CurrentPrincipal principal, IEnumerable<Guid> roots,
        CancellationToken ct)
    {
        var ids = roots.Distinct().ToList();
        if (ids.Count == 0) return [];
        var decisions = await authorization.AuthorizeManyAsync(principal, NodeActions.Read, ids, ct);
        return ids.Where(id => decisions.GetValueOrDefault(id) is AuthorizationDecision.Allowed).ToHashSet();
    }
}
