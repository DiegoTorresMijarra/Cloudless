using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Domain.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Security;

public static class InteractiveSessionExtensions
{
    /// <summary>
    /// The endpoint needs an <c>InteractiveSession</c> (D2): only a Pwa Session passes. Without a valid principal the answer is 401;
    /// a Device gets <c>403 session_kind_not_allowed</c>, a Token or an OAuthClient <c>403 interactive_session_required</c>, and the
    /// denial is audited as <c>identity.access.denied</c>. <paramref name="operation"/> names the endpoint in the audit.
    /// </summary>
    public static TBuilder RequireInteractiveSession<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireCurrentPrincipal();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<CheckInteractiveSession>()
                .ExecuteAsync(principal, operation, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (code is null)
                return await next(context);

            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "An interactive session is required",
                extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}
