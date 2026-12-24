using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Security;

public static class OwnDeviceSessionExtensions
{
    /// <summary>
    /// The endpoint of Identity needs a <c>DeviceSession</c>: only a Device Session passes. Without a valid principal the answer is
    /// 401; any other Session or a Token gets <c>403 device_session_required</c>, audited as <c>identity.access.denied</c>.
    /// </summary>
    public static TBuilder RequireOwnDeviceSession<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireCurrentPrincipal();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<CheckOwnDeviceSession>()
                .ExecuteAsync(principal, operation, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (code is null)
                return await next(context);

            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "A Device Session is required",
                extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}
