using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Security;

/// <summary>
/// The policies <c>AdminOrAbove</c> and <c>Superadmin</c> (identity.md 5). Both include <c>InteractiveSession</c> first, so a Device, a Token or an
/// OAuthClient Session is refused with the D2 error before the role is looked at. A role that is too low is <c>403 insufficient_role</c> and is
/// audited as <c>identity.access.denied</c>. The use cases check the role again (defense in depth).
/// </summary>
public static class RolePolicyExtensions
{
    public static TBuilder RequireAdminOrAbove<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireRole(GlobalRole.Admin, operation);

    public static TBuilder RequireSuperadmin<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireRole(GlobalRole.Superadmin, operation);

    private static TBuilder RequireRole<TBuilder>(this TBuilder builder, GlobalRole minimum, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireInteractiveSession(operation);
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<CheckGlobalRole>()
                .ExecuteAsync(principal, minimum, operation, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            return code is null
                ? await next(context)
                : Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The role of the user is not enough",
                    extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}
