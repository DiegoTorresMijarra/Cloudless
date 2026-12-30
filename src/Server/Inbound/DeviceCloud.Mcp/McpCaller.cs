using System.Security.Claims;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Mcp;

/// <summary>
/// Whose quota a call spends: the Token, or the user and the OAuth client (not the Session nor the grant: consenting again
/// does not renew it).
/// </summary>
internal sealed record McpCaller(string Credential, Guid UserId, AuditPrincipal Principal)
{
    public static McpCaller? From(ClaimsPrincipal? user)
    {
        if (!Guid.TryParse(user?.FindFirst(IdentityClaims.Subject)?.Value, out var userId))
            return null;
        if (Guid.TryParse(user.FindFirst(IdentityClaims.Token)?.Value, out var tokenId))
            return new($"token:{tokenId:N}", userId, AuditPrincipal.Token(tokenId, userId));
        return user.FindFirst(IdentityClaims.ClientId)?.Value is { Length: > 0 } client
            ? new($"client:{userId:N}:{client}", userId, AuditPrincipal.User(userId))
            : null;
    }
}
