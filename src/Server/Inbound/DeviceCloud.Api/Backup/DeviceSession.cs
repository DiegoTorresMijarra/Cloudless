using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class DeviceSessionExtensions
{
    /// <summary>
    /// The endpoint needs a <c>DeviceSession</c>: only a Device Session passes. Without a valid principal the answer is 401; any other
    /// Session gets <c>403 device_session_required</c> and the denial is audited as <c>backup.access.denied</c>.
    /// </summary>
    public static TBuilder RequireDeviceSession<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireCurrentPrincipal();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<CheckDeviceSession>()
                .ExecuteAsync(principal, operation, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (code is null)
                return await next(context);

            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "A Device Session is required",
                extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}

public static class ManageSessionExtensions
{
    /// <summary>
    /// The endpoint manages Jobs: only an interactive (Pwa) user Session passes. A Device Session gets <c>403 session_kind_not_allowed</c>;
    /// a Token or non-interactive Session, <c>403 interactive_session_required</c>. Both are audited as <c>backup.access.denied</c>.
    /// </summary>
    public static TBuilder RequireManageSession<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireCurrentPrincipal();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<CheckManageSession>()
                .ExecuteAsync(principal, operation, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (code is null)
                return await next(context);

            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });
        });
        return builder;
    }
}
