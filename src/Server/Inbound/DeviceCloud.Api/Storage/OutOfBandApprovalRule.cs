using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Storage;

/// <summary>
/// Q160 (identity.md 15.4): over REST there is no request that a person can approve, so an OAuth client that requires out-of-band approval
/// destroys nothing and gets <c>403 out_of_band_approval_required</c>. What it cannot read stays a <c>404</c>. Sessions, Tokens and clients without
/// the option are not affected. The principal is read on every request, so a change of the option applies at once.
/// </summary>
internal static class OutOfBandApprovalRule
{
    public static bool MustApproveOutOfBand(this CurrentPrincipal principal) =>
        principal is { SessionKind: SessionKind.OAuthClient, RequireOutOfBandApproval: true };

    public static IResult Refusal() => StorageProblemResults.From(IdentityErrorCodes.OutOfBandApprovalRequired);

    /// <summary>For a route that always destroys and takes the id of a Node in <paramref name="routeKey"/>.</summary>
    public static TBuilder RequireApprovalForNode<TBuilder>(this TBuilder builder, string routeKey = "id") where TBuilder : IEndpointConventionBuilder =>
        builder.Refuse(async (http, principal) =>
        {
            var code = await ReadDenialRule.TranslateAsync(ReadDenialRule.DeniedCode, principal, Guid.Parse((string)http.Request.RouteValues[routeKey]!),
                "node_not_found", http.RequestServices.GetRequiredService<IAuthorizationService>(), http.RequestAborted);
            return code == ReadDenialRule.DeniedCode ? Refusal() : StorageProblemResults.From(code);
        });

    /// <summary>For a route that always destroys and takes the id of a Space in <c>id</c>.</summary>
    public static TBuilder RequireApprovalForSpace<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.Refuse((http, principal) => StorageProblemResults.RunAsync(async () =>
        {
            try
            {
                await http.RequestServices.GetRequiredService<SpaceUseCases>().GetAsync(principal, Guid.Parse((string)http.Request.RouteValues["id"]!),
                    http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            }
            catch (SpaceException e) when (e.Code == ReadDenialRule.DeniedCode)
            {
                return StorageProblemResults.From("space_not_found");
            }

            return Refusal();
        }));

    private static TBuilder Refuse<TBuilder>(this TBuilder builder, Func<HttpContext, CurrentPrincipal, Task<IResult>> answer) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new OutOfBandApprovalMetadata());
        builder.AddEndpointFilter(async (context, next) =>
        {
            var principal = context.HttpContext.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
            return principal.MustApproveOutOfBand() ? await answer(context.HttpContext, principal) : await next(context);
        });
        return builder;
    }
}
