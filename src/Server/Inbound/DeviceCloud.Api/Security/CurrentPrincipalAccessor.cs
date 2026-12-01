using System.Security.Claims;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Security;

/// <summary>The authenticated principal of the current request, built from the claims of the access token (identity.md 3.4).</summary>
public interface ICurrentPrincipalAccessor
{
    /// <summary>
    /// <c>null</c> when the request is anonymous or the claims are not valid (for example an unknown <c>dc_kind</c>): the
    /// caller must answer 401 in both cases.
    /// </summary>
    CurrentPrincipal? Current { get; }
}

/// <summary>Translates the claims of an access token into a <see cref="CurrentPrincipal"/>.</summary>
public static class CurrentPrincipalMapper
{
    public static CurrentPrincipal? TryMap(ClaimsPrincipal? user)
    {
        if (user?.Identity is not { IsAuthenticated: true })
            return null;

        if (!Guid.TryParse(user.FindFirstValue(IdentityClaims.Subject), out var userId))
            return null;

        if (user.FindFirstValue(IdentityClaims.Kind) == IdentityClaims.KindToken)
            return MapToken(user, userId);

        SessionKind kind;
        switch (user.FindFirstValue(IdentityClaims.Kind))
        {
            case IdentityClaims.KindPwa: kind = SessionKind.Pwa; break;
            case IdentityClaims.KindDevice: kind = SessionKind.Device; break;
            case IdentityClaims.KindOAuthClient: kind = SessionKind.OAuthClient; break;
            default: return null; // missing or unknown kind: never guess
        }

        Guid? sessionId = null;
        if (user.FindFirstValue(IdentityClaims.Session) is { } rawSession)
        {
            if (!Guid.TryParse(rawSession, out var parsed)) return null;
            sessionId = parsed;
        }

        var principalId = userId;
        var type = PrincipalType.User;
        if (kind == SessionKind.Device)
        {
            // A Device is the principal, its owner the User (identity.md 3.4).
            if (!Guid.TryParse(user.FindFirstValue(IdentityClaims.Device), out var deviceId)) return null;
            principalId = deviceId;
            type = PrincipalType.Device;
        }

        // dc_role is informative: the authorization re-reads the role from the database (issue 0024). Unknown means least privilege.
        var role = MapRole(user);

        return new CurrentPrincipal(type, principalId, userId, role, Scope: null, sessionId, kind);
    }

    /// <summary>An opaque Token (issue 0030): the Token is the principal, its owner the User, and it has no Session.</summary>
    private static CurrentPrincipal? MapToken(ClaimsPrincipal user, Guid ownerId)
    {
        if (!Guid.TryParse(user.FindFirstValue(IdentityClaims.Token), out var tokenId)) return null;

        var nodes = new List<Guid>();
        foreach (var raw in user.FindAll(IdentityClaims.ScopeNode).Select(c => c.Value))
        {
            if (!Guid.TryParse(raw, out var node)) return null;
            nodes.Add(node);
        }

        return new CurrentPrincipal(PrincipalType.Token, tokenId, ownerId, MapRole(user), new TokenScope(nodes,
            [.. user.FindAll(IdentityClaims.ScopeAction).Select(c => c.Value)]), SessionId: null, SessionKind: null);
    }

    // dc_role is informative for Sessions (the authorization re-reads it); for Tokens the handler writes the current one. Unknown means least privilege.
    private static GlobalRole MapRole(ClaimsPrincipal user) => user.FindFirstValue(IdentityClaims.Role) switch
    {
        "superadmin" => GlobalRole.Superadmin,
        "admin" => GlobalRole.Admin,
        _ => GlobalRole.User,
    };
}

internal sealed class HttpCurrentPrincipalAccessor(IHttpContextAccessor http) : ICurrentPrincipalAccessor
{
    public CurrentPrincipal? Current => CurrentPrincipalMapper.TryMap(http.HttpContext?.User);
}

public static class CurrentPrincipalExtensions
{
    public static IServiceCollection AddCurrentPrincipalAccessor(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentPrincipalAccessor, HttpCurrentPrincipalAccessor>();
        return services;
    }

    /// <summary>
    /// Requires an authenticated request whose claims make a valid <see cref="CurrentPrincipal"/>; anything else is 401
    /// (including an authenticated token with an unknown <c>dc_kind</c>).
    /// </summary>
    public static TBuilder RequireCurrentPrincipal<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var accessor = context.HttpContext.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>();
            return accessor.Current is null ? Results.Unauthorized() : await next(context);
        });
        return builder;
    }
}
