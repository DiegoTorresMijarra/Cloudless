using DeviceCloud.Api.Security;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Approvals;

/// <summary><c>ReauthProof</c> belongs to issue 0304; it is not read yet.</summary>
public sealed record ApproveBody(string? ParamsHash, string? ViewHash, string? ReauthProof);

/// <summary>The REST API of approvals.md section 10: only from a Pwa Session.</summary>
public static class ApprovalEndpoints
{
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/approvals/{id:guid}/approve", async (Guid id, ApproveBody body, HttpContext http, ApproveRequest useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), id, IfMatch(http), body.ParamsHash, body.ViewHash, Address(http), ct);
                return Results.Ok();
            })
            .RequireInteractiveSession("approvals.approve");

        routes.MapPost("/api/approvals/{id:guid}/reject", async (Guid id, HttpContext http, RejectRequest useCase, CancellationToken ct) =>
            {
                var code = await useCase.ExecuteAsync(Principal(http), id, IfMatch(http), Address(http), ct);
                return code is null ? Results.NoContent() : Problem(code);
            })
            .RequireInteractiveSession("approvals.reject");
        return routes;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    /// <summary>The version from <c>If-Match</c>: null when absent or <c>*</c>; -1 (never a version) when it cannot be read.</summary>
    private static int? IfMatch(HttpContext http)
    {
        var raw = http.Request.Headers.IfMatch.ToString().Trim();
        if (raw.Length == 0 || raw == "*") return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        return int.TryParse(raw.Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
    }

    private static IResult Problem(string code, IDictionary<string, object?>? extensions = null)
    {
        var values = extensions ?? new Dictionary<string, object?>();
        values["code"] = code;
        return Results.Problem(statusCode: StatusOf(code), title: code, extensions: values);
    }

    internal static int StatusOf(string code) => code switch
    {
        ApprovalErrorCodes.NotFound => StatusCodes.Status404NotFound,
        ApprovalErrorCodes.OwnerOnly or ApprovalErrorCodes.InteractiveSessionRequired => StatusCodes.Status403Forbidden,
        ApprovalErrorCodes.ParamsMismatch or ApprovalErrorCodes.Stale or ApprovalErrorCodes.NotPending or ApprovalErrorCodes.Expired
            => StatusCodes.Status409Conflict,
        ApprovalErrorCodes.VersionMismatch => StatusCodes.Status412PreconditionFailed,
        ApprovalErrorCodes.VersionRequired => StatusCodes.Status428PreconditionRequired,
        _ => StatusCodes.Status400BadRequest,
    };
}
