using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Api.Security;
using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Approvals;

public sealed record ApproveBody(string? ParamsHash, string? ViewHash, string? ReauthProof);

public sealed record ApproveResponse(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailureCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? ShownOnce);

/// <summary>The REST API of approvals.md section 10: only from a Pwa Session.</summary>
public static class ApprovalEndpoints
{
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/approvals", async (HttpContext http, ListApprovals list, string? status, string? scope, string? cursor, CancellationToken ct) =>
        {
            var result = await list.ExecuteAsync(Principal(http), status, scope, cursor, Address(http), ct);
            return result.Code is null ? Results.Ok(result.Value) : Problem(result.Code);
        }).RequireInteractiveSession("approvals.read");

        routes.MapGet("/api/approvals/summary", async (HttpContext http, GetApprovalSummaryCount summary, CancellationToken ct) =>
        {
            var result = await summary.ExecuteAsync(Principal(http), ct);
            return result.Code is null ? Results.Ok(result.Value) : Problem(result.Code);
        }).RequireInteractiveSession("approvals.read");

        routes.MapGet("/api/approvals/{id:guid}", async (Guid id, HttpContext http, GetApproval get, CancellationToken ct) =>
        {
            var result = await get.ExecuteAsync(Principal(http), id, Address(http), ct);
            if (result.Value is not { } detail) return Problem(result.Code!);
            http.Response.Headers.ETag = $"\"{detail.Version}\"";
            return Results.Ok(detail);
        }).RequireInteractiveSession("approvals.read");

        routes.MapPost("/api/approvals/{id:guid}/approve", async (Guid id, ApproveBody body, HttpContext http, ApproveRequest useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), id, IfMatch(http), body.ParamsHash, body.ViewHash, body.ReauthProof, Address(http), ct);
                if (result.Code is { } code)
                    return result.View is { } view
                        ? Problem(code, new Dictionary<string, object?> { ["view"] = view.Content, ["viewHash"] = view.ViewHash })
                        : result.Reason is { } reason ? Problem(code, new Dictionary<string, object?> { ["reason"] = reason }) : Problem(code);
                if (result.Unavailable)
                    return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                        detail: "Este servidor todavía no puede ejecutar la operación. La solicitud sigue pendiente.");

                // What the execution shows once must not stay in any cache.
                http.Response.Headers.CacheControl = "no-store";
                var outcome = result.Outcome!;
                return Results.Ok(new ApproveResponse(outcome.StatusName, outcome.Result, outcome.FailureCode,
                    outcome.ShownOnce));
            })
            .RequireInteractiveSession("approvals.approve");

        routes.MapPost("/api/approvals/{id:guid}/reject", async (Guid id, HttpContext http, RejectRequest useCase, CancellationToken ct) =>
            {
                var code = await useCase.ExecuteAsync(Principal(http), id, IfMatch(http), Address(http), ct);
                return code is null ? Results.NoContent() : Problem(code);
            })
            .RequireInteractiveSession("approvals.reject");

        routes.MapPost("/api/approvals/{id:guid}/acknowledge", async (Guid id, HttpContext http, AcknowledgeApprovalNotice useCase, CancellationToken ct) =>
            {
                var code = await useCase.ExecuteAsync(Principal(http), id, Address(http), ct);
                return code is null ? Results.NoContent() : Problem(code);
            })
            .RequireInteractiveSession("approvals.read");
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
        ApprovalsErrorCodes.NotFound => StatusCodes.Status404NotFound,
        ApprovalsErrorCodes.OwnerOnly or ApprovalsErrorCodes.SuperadminRequired or ApprovalsErrorCodes.InteractiveSessionRequired
            or ApprovalsErrorCodes.ReauthenticationRequired or ApprovalsErrorCodes.ReauthenticationInvalid => StatusCodes.Status403Forbidden,
        ApprovalsErrorCodes.ParamsMismatch or ApprovalsErrorCodes.Stale or ApprovalsErrorCodes.NotPending or ApprovalsErrorCodes.Expired
            => StatusCodes.Status409Conflict,
        ApprovalsErrorCodes.VersionMismatch => StatusCodes.Status412PreconditionFailed,
        ApprovalsErrorCodes.VersionRequired => StatusCodes.Status428PreconditionRequired,
        _ => StatusCodes.Status400BadRequest,
    };
}
