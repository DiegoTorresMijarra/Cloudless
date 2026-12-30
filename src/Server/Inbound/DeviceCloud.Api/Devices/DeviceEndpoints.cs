using DeviceCloud.Identity.Contracts;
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
public sealed record DeviceLinkCodeResponse(string Code, DateTimeOffset ExpiresAt, Guid? DeviceId);

/// <summary>Body of <c>POST /api/devices/link-codes</c>: optional. With <c>DeviceId</c> the code relinks that Device (Q34).</summary>
public sealed record DeviceLinkCodeRequest(Guid? DeviceId);

/// <summary>A Device in <c>GET /api/devices</c> (identity.md 10.5). <c>Status</c>: <c>active</c>, <c>relink_required</c> or <c>revoked</c>.</summary>
public sealed record DeviceResponse(Guid Id, Guid UserId, string Name, string Platform, string Status, DateTimeOffset LinkedAt, DateTimeOffset? RelinkedAt,
    DateTimeOffset? LastSeenAt, DateTimeOffset? RevokedAt);

public sealed record RenameDeviceRequest(string? Name);

/// <summary>Body of <c>POST /api/devices/me/unlink</c> (identity.md 13.1): optional; <c>Revoke</c> is false by default.</summary>
public sealed record UnlinkDeviceRequest(bool? Revoke);

public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/devices/link-codes", async (DeviceLinkCodeRequest? request, ICurrentPrincipalAccessor accessor, IssueDeviceLinkCode useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, request?.DeviceId, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);

            http.Response.Headers.CacheControl = "no-store"; // the only response that carries the code
            return Results.Created("/api/devices", new DeviceLinkCodeResponse(result.Code!, result.ExpiresAt!.Value, result.DeviceId));
        }).RequireInteractiveSession("device.link_code.issue");

        routes.MapGet("/api/devices", async (Guid? userId, bool? includeRevoked, ICurrentPrincipalAccessor accessor, ListDevices useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, userId, includeRevoked ?? false, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded
                ? Results.Ok(result.Devices!.Select(d => new DeviceResponse(d.Id, d.UserId, d.Name, d.Platform, d.Status, d.LinkedAt, d.RelinkedAt, d.LastSeenAt, d.RevokedAt)))
                : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("device.list");

        routes.MapPatch("/api/devices/{id:guid}", async (Guid id, RenameDeviceRequest request, ICurrentPrincipalAccessor accessor, RenameDevice useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, request.Name, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("device.rename");

        routes.MapPost("/api/devices/{id:guid}/revoke", async (Guid id, ICurrentPrincipalAccessor accessor, RevokeDevice useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("device.revoke");

        // Q69, issue 0135: only the owner; the use case answers device_not_found to anyone else.
        routes.MapPost("/api/devices/{id:guid}/force-relink", async (Guid id, ICurrentPrincipalAccessor accessor, ForceDeviceRelink useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("device.force_relink");

        // identity.md 13.1, issue 0182: the Device is the one of the Session; the body carries no id.
        routes.MapPost("/api/devices/me/unlink", async (UnlinkDeviceRequest? request, ICurrentPrincipalAccessor accessor, ReleaseOwnDeviceCredential release,
            RevokeOwnDevice revoke, HttpContext http, CancellationToken ct) =>
        {
            var source = http.Connection.RemoteIpAddress?.ToString();
            var result = request?.Revoke == true
                ? await revoke.ExecuteAsync(accessor.Current!, source, ct)
                : await release.ExecuteAsync(accessor.Current!, source, ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireOwnDeviceSession("device.unlink");

        return routes;
    }
}
