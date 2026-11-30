using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Devices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Devices;

/// <summary>
/// The code to link a Device (<c>POST /api/devices/link-codes</c>, identity.md 10.4). <c>Code</c> is <c>XXXX-XXXX</c> and exists only in
/// this response: the server keeps just its hash.
/// </summary>
public sealed record DeviceLinkCodeResponse(string Code, DateTimeOffset ExpiresAt);

public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/devices/link-codes", async (ICurrentPrincipalAccessor accessor, IssueDeviceLinkCode useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);

            http.Response.Headers.CacheControl = "no-store"; // the only response that carries the code
            return Results.Created("/api/devices", new DeviceLinkCodeResponse(result.Code!, result.ExpiresAt!.Value));
        }).RequireInteractiveSession("device.link_code.issue");

        return routes;
    }
}
