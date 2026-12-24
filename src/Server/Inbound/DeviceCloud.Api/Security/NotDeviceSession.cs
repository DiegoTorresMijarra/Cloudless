using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DeviceCloud.Api.Security;

public static class NotDeviceSessionExtensions
{
    /// <summary>
    /// Closes the endpoint to Device Sessions (issue 0217, decision U1): they get <c>403 session_kind_not_allowed</c> before anything is
    /// resolved, so the answer does not depend on whether the Node exists. <paramref name="check"/> is the use case of the module that owns
    /// the route: it audits the denial and returns the code. It only rejects a Device, so anonymous routes and the other principals pass
    /// untouched; the administration routes under <c>/api/admin</c> keep their own policy.
    /// </summary>
    public static TBuilder RequireNotDeviceSession<TBuilder>(this TBuilder builder,
        Func<IServiceProvider, CurrentPrincipal, string?, CancellationToken, Task<string?>> check) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = (http.RequestServices.GetService(typeof(ICurrentPrincipalAccessor)) as ICurrentPrincipalAccessor)?.Current;
            if (principal is null || http.Request.Path.StartsWithSegments("/api/admin"))
                return await next(context);

            var code = await check(http.RequestServices, principal, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            return code is null
                ? await next(context)
                : Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "A Device Session cannot use this API",
                    extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}
