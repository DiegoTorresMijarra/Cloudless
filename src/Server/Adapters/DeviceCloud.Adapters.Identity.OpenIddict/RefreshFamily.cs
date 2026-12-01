using System.Text.Json.Nodes;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// The redemptions of one family are serialized (identity.md 6.5, Q33, issue 0034): a refresh grant opens a transaction and locks the
/// row of its Session (the authorization entry, <c>SELECT ... FOR UPDATE</c>) before OpenIddict reads the token, and keeps it until the
/// response is written (<see cref="RefreshFamilyCommit"/>). A second redemption of the same family waits and then sees everything the
/// first one did: the redemption of the token, the superseded successors and the new one. Other families do not wait.
/// </summary>
internal sealed class RefreshFamilyLock(OidcDbContext db) : IOpenIddictServerHandler<ValidateTokenContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateTokenContext>()
            .UseScopedHandler<RefreshFamilyLock>()
            .SetOrder(OpenIddictServerHandlers.Protection.RestoreTokenEntryProperties.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(ValidateTokenContext context)
    {
        if (context.EndpointType != OpenIddictServerEndpointType.Token || context.Request?.IsRefreshTokenGrantType() != true
            || context.Principal is not { } principal || principal.GetTokenType() != TokenTypeIdentifiers.RefreshToken
            || !Guid.TryParse(principal.GetAuthorizationId(), out var session) || db.Database.CurrentTransaction is not null)
            return;

        await db.Database.BeginTransactionAsync(context.CancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM identity.oidc_authorizations WHERE \"Id\" = {session} FOR UPDATE", context.CancellationToken);
    }
}

/// <summary>
/// Commits the transaction of <see cref="RefreshFamilyLock"/> before the token response leaves (success or error: a reuse revokes
/// the family and that must stay). If the request fails before, disposing the context rolls it back.
/// </summary>
internal sealed class RefreshFamilyCommit(OidcDbContext db) : IOpenIddictServerHandler<ApplyTokenResponseContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ApplyTokenResponseContext>()
            .UseScopedHandler<RefreshFamilyCommit>()
            .SetOrder(int.MinValue + 100_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(ApplyTokenResponseContext context)
    {
        if (db.Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync(context.CancellationToken);
            await transaction.DisposeAsync();
        }
    }
}

/// <summary>
/// Remembers the successors of a refresh token so that only the newest chain survives a retry inside the grace (Q33). Each refresh
/// appends the id of the new refresh token to <c>dc_successors</c> of the redeemed one; a retry of an already redeemed token first marks
/// its earlier successors that are still valid as redeemed and superseded (<c>dc_superseded</c>), not revoked: presenting one of them
/// later is reuse (<see cref="RefreshTokenReuseDetection"/>). It runs after OpenIddict created the entry of the new refresh token.
/// </summary>
internal sealed class RefreshFamilySuccessors(OidcDbContext db) : IOpenIddictServerHandler<ProcessSignInContext>
{
    public const string SuccessorsProperty = "dc_successors";
    public const string SupersededProperty = "dc_superseded";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseScopedHandler<RefreshFamilySuccessors>()
            .SetOrder(OpenIddictServerHandlers.GenerateRefreshToken.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(ProcessSignInContext context)
    {
        if (context.EndpointType != OpenIddictServerEndpointType.Token || !context.Request.IsRefreshTokenGrantType()
            || !Guid.TryParse(context.RefreshTokenPrincipal?.GetTokenId(), out var issued))
            return;
        var presented = context.Transaction.GetProperty<ProcessAuthenticationContext>(typeof(ProcessAuthenticationContext).FullName!)
            ?.RefreshTokenPrincipal?.GetTokenId();
        if (!Guid.TryParse(presented, out var redeemedId)
            || await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().FindAsync([redeemedId], context.CancellationToken) is not { } redeemed)
            return;

        var family = Read(redeemed.Properties);
        if (family.Successors.Count > 0)
        {
            var now = context.Options.TimeProvider.GetUtcNow().UtcDateTime;
            var earlier = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>()
                .Where(t => family.Successors.Contains(t.Id) && t.Status == Statuses.Valid)
                .ToListAsync(context.CancellationToken);
            foreach (var successor in earlier)
            {
                successor.Status = Statuses.Redeemed;
                successor.RedemptionDate ??= now;
                successor.Properties = Write(successor.Properties, o => o[SupersededProperty] = true);
                successor.ConcurrencyToken = Guid.NewGuid().ToString();
            }
        }

        redeemed.Properties = Write(redeemed.Properties, o =>
        {
            var list = o[SuccessorsProperty] as JsonArray ?? [];
            list.Add(issued.ToString());
            o[SuccessorsProperty] = list.DeepClone();
        });
        redeemed.ConcurrencyToken = Guid.NewGuid().ToString();
        await db.SaveChangesAsync(context.CancellationToken);
    }

    public sealed record Family(IReadOnlyList<Guid> Successors, bool Superseded);

    public static Family Read(string? properties)
    {
        if (string.IsNullOrEmpty(properties) || JsonNode.Parse(properties) is not JsonObject o)
            return new Family([], false);
        var successors = o[SuccessorsProperty] is JsonArray list
            ? list.Select(n => Guid.TryParse(n?.GetValue<string>(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList()
            : [];
        return new Family(successors, o[SupersededProperty] is JsonValue v && v.TryGetValue<bool>(out var superseded) && superseded);
    }

    private static string Write(string? properties, Action<JsonObject> change)
    {
        var o = (string.IsNullOrEmpty(properties) ? null : JsonNode.Parse(properties) as JsonObject) ?? [];
        change(o);
        return o.ToJsonString();
    }
}
