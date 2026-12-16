using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class RunEndpoints
{
    /// <summary>Issue 0111: open or resume (agent), read and cancel (agent or owner in the PWA) a Run (protocolo-backup.md 4.3, 4.4 and 4.11).</summary>
    public static IEndpointRouteBuilder MapBackupRunEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/backup/runs", async (HttpContext http, OpenRun useCase, CancellationToken ct) =>
            {
                OpenRunRequest? body;
                try { body = await http.Request.ReadFromJsonAsync<OpenRunRequest>(ProtocolJson.Options, ct); }
                catch (System.Text.Json.JsonException) { body = null; }
                if (body is null) return JobEndpoints.Problem("invalid_request");
                var trigger = body.Trigger == RunTrigger.Manual ? "manual" : "scheduled";
                var result = await useCase.OpenAsync(Principal(http), new OpenRunCommand(body.JobId, trigger), Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var status = result.Value!.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK;
                return Results.Json(ToDto(result.Value, resumed: result.Value.Created ? null : true), ProtocolJson.Options, statusCode: status);
            })
            .RequireDeviceSession("runs.open");

        routes.MapGet("/api/backup/runs/{id:guid}", async (Guid id, HttpContext http, GetRun useCase, CancellationToken ct) =>
            {
                var result = await useCase.GetAsync(Principal(http), id, Address(http), ct);
                return result.IsOk ? Results.Json(ToDto(result.Value!, resumed: null), ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireCurrentPrincipal();

        routes.MapPost("/api/backup/runs/{id:guid}/cancel", async (Guid id, HttpContext http, CancelRun useCase, CancellationToken ct) =>
            {
                // The PWA sends no body; the agent sends { failed, reason }.
                CancelRunRequest body;
                try
                {
                    body = http.Request.HasJsonContentType()
                        ? await http.Request.ReadFromJsonAsync<CancelRunRequest>(ProtocolJson.Options, ct) ?? new CancelRunRequest(false, null)
                        : new CancelRunRequest(false, null);
                }
                catch (System.Text.Json.JsonException) { return JobEndpoints.Problem("invalid_request"); }
                var result = await useCase.CancelAsync(Principal(http), id, body.Failed, Address(http), ct);
                return result.IsOk ? Results.NoContent() : JobEndpoints.Problem(result.Code!);
            })
            .RequireCurrentPrincipal();
        return routes;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static T Parse<T>(string snake) where T : struct, Enum => Enum.Parse<T>(snake.Replace("_", "", StringComparison.Ordinal), ignoreCase: true);

    // The wire has no "done" phase (the plan is finished once the Run is uploading): it travels as null.
    internal static RunDto ToDto(RunView v, bool? resumed) => new(v.Id, v.JobId, Parse<DeviceCloud.Contracts.Backup.V1.RunState>(v.State),
        v.PlanPhase is null or "done" ? null : Parse<DeviceCloud.Contracts.Backup.V1.PlanPhase>(v.PlanPhase), v.JobRevision, v.StartedAt,
        v.AcceptedBatches, v.AcceptedEntries, resumed, v.EndReason, v.FinishedAt);
}
