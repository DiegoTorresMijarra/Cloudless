using DeviceCloud.Api.Security;
using DeviceCloud.Api.Storage;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public sealed record FiltersDto(IReadOnlyList<string>? Include, IReadOnlyList<string>? Exclude, long? MaxFileSizeBytes, bool ExcludeHidden);

public sealed record SourceRequest(string? Name, string? ClientPath, FiltersDto? Filters);

public sealed record ScheduleDto(string? Kind, int? IntervalMinutes, string? Cron, string? TimeZone, bool WifiOnly, bool ChargingOnly);

/// <summary>Body of <c>POST /api/backup/jobs</c> and <c>PUT /api/backup/jobs/{id}</c> (backup.md 7.1); <c>deviceId</c> is ignored on PUT.</summary>
public sealed record JobRequest(Guid? DeviceId, string? Name, Guid? TargetFolderId, IReadOnlyList<SourceRequest>? Sources, ScheduleDto? Schedule,
    FiltersDto? Filters, string? DeleteMode, bool? Enabled);

/// <summary><c>ClientPath</c> is omitted when the viewer is a manager of the owner (issue 0127).</summary>
public sealed record SourceDto(string Name, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ClientPath, FiltersDto? Filters);

public sealed record LastRunDto(Guid RunId, string State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

public sealed record JobDto(Guid Id, Guid DeviceId, string Name, Guid TargetFolderId, Guid DeviceRootNodeId, string DeviceRootPath, bool DeviceRootReused,
    IReadOnlyList<SourceDto> Sources, ScheduleDto Schedule, FiltersDto Filters, string DeleteMode, bool Enabled, DateTimeOffset? RunRequestedAt, int Revision,
    LastRunDto? LastRun, DateTimeOffset? OverdueSince = null, DateTimeOffset? LastSuccessfulRunAt = null);

public sealed record RunRequestedDto(DateTimeOffset RunRequestedAt);

public static class JobEndpoints
{
    /// <summary>Issue 0109: Job management from an interactive Session (backup.md 7.1).</summary>
    public static IEndpointRouteBuilder MapBackupJobEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/backup/jobs", async (JobRequest body, HttpContext http, CreateJob useCase, CancellationToken ct) =>
            {
                if (body.DeviceId is not { } device) return Problem(JobErrorCodes.DeviceNotFound);
                var result = await useCase.ExecuteAsync(Principal(http), new CreateJobCommand(device, ToDefinition(body)), Address(http), ct);
                if (!result.IsOk) return Problem(result.Code!, result.ClientPath);
                SetETag(http, result.Value!.Revision);
                return Results.Json(ToDto(result.Value), ProtocolJson.Options, statusCode: StatusCodes.Status201Created);
            })
            .RequireManageSession("backup.jobs.create")
            .HideUnreadable(routeKey: null);

        routes.MapGet("/api/backup/jobs", async (Guid? deviceId, Guid? userId, HttpContext http, QueryJobs useCase, CancellationToken ct) =>
            {
                var result = await useCase.ListAsync(Principal(http), deviceId, userId, Address(http), ct);
                return result.IsOk ? Results.Json(result.Value!.Select(ToDto).ToList(), ProtocolJson.Options) : Problem(result.Code!);
            })
            .RequireManageSession("backup.jobs.list");

        routes.MapGet("/api/backup/jobs/{id:guid}", async (Guid id, HttpContext http, QueryJobs useCase, CancellationToken ct) =>
            {
                var result = await useCase.GetAsync(Principal(http), id, Address(http), ct);
                if (!result.IsOk) return Problem(result.Code!);
                SetETag(http, result.Value!.Revision);
                return Results.Json(ToDto(result.Value), ProtocolJson.Options);
            })
            .RequireManageSession("backup.jobs.get");

        routes.MapPut("/api/backup/jobs/{id:guid}", async (Guid id, JobRequest body, HttpContext http, UpdateJob useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), id, IfMatch(http), ToDefinition(body), Address(http), ct);
                if (!result.IsOk) return Problem(result.Code!, result.ClientPath);
                SetETag(http, result.Value!.Revision);
                return Results.Json(ToDto(result.Value), ProtocolJson.Options);
            })
            .RequireManageSession("backup.jobs.update")
            .HideUnreadable(routeKey: null);

        routes.MapDelete("/api/backup/jobs/{id:guid}", async (Guid id, HttpContext http, ManageJob useCase, CancellationToken ct) =>
            {
                var result = await useCase.DeleteAsync(Principal(http), id, Address(http), ct);
                return result.IsOk ? Results.NoContent() : Problem(result.Code!);
            })
            .RequireManageSession("backup.jobs.delete");

        routes.MapPost("/api/backup/jobs/{id:guid}/enable", async (Guid id, HttpContext http, ManageJob useCase, CancellationToken ct) =>
            {
                var result = await useCase.SetEnabledAsync(Principal(http), id, true, Address(http), ct);
                return result.IsOk ? Results.NoContent() : Problem(result.Code!);
            })
            .RequireManageSession("backup.jobs.enable");

        routes.MapPost("/api/backup/jobs/{id:guid}/disable", async (Guid id, HttpContext http, ManageJob useCase, CancellationToken ct) =>
            {
                var result = await useCase.SetEnabledAsync(Principal(http), id, false, Address(http), ct);
                return result.IsOk ? Results.NoContent() : Problem(result.Code!);
            })
            .RequireManageSession("backup.jobs.disable");

        routes.MapPost("/api/backup/jobs/{id:guid}/run-now", async (Guid id, HttpContext http, ManageJob useCase, CancellationToken ct) =>
            {
                var result = await useCase.RequestRunAsync(Principal(http), id, Address(http), ct);
                return result.IsOk
                    ? Results.Json(new RunRequestedDto(result.Value), ProtocolJson.Options, statusCode: StatusCodes.Status202Accepted)
                    : Problem(result.Code!);
            })
            .RequireManageSession("backup.jobs.run_now");
        return routes;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static FiltersInput? ToInput(FiltersDto? f) => f is null ? null : new FiltersInput(f.Include, f.Exclude, f.MaxFileSizeBytes, f.ExcludeHidden);

    private static JobDefinition ToDefinition(JobRequest r) => new(
        r.Name ?? "", r.TargetFolderId ?? Guid.Empty,
        (r.Sources ?? []).Select(s => new SourceInput(s.Name ?? "", s.ClientPath ?? "", ToInput(s.Filters))).ToList(),
        new ScheduleInput(r.Schedule?.Kind ?? "", r.Schedule?.IntervalMinutes, r.Schedule?.Cron, r.Schedule?.TimeZone ?? "", r.Schedule?.WifiOnly ?? false, r.Schedule?.ChargingOnly ?? false),
        ToInput(r.Filters), r.DeleteMode ?? "keep", r.Enabled);

    private static FiltersDto? ToDto(FiltersInput? f) => f is null ? null : new FiltersDto(f.Include, f.Exclude, f.MaxFileSizeBytes, f.ExcludeHidden);

    internal static JobDto ToDto(JobView v) => new(v.Id, v.DeviceId, v.Name, v.TargetFolderId, v.DeviceRootNodeId, v.DeviceRootPath, v.DeviceRootReused,
        v.Sources.Select(x => new SourceDto(x.Name, v.ClientPathsHidden ? null : x.ClientPath, ToDto(x.Filters))).ToList(),
        new ScheduleDto(v.Schedule.Kind, v.Schedule.IntervalMinutes, v.Schedule.Cron, v.Schedule.TimeZone, v.Schedule.WifiOnly, v.Schedule.ChargingOnly),
        ToDto(v.Filters)!, v.DeleteMode, v.Enabled, v.RunRequestedAt, v.Revision,
        v.LastRun is null ? null : new LastRunDto(v.LastRun.RunId, v.LastRun.State, v.LastRun.StartedAt, v.LastRun.FinishedAt), v.OverdueSince, v.LastSuccessfulRunAt);

    /// <summary>The expected revision from <c>If-Match</c>: null when absent or <c>*</c>; -1 (never equal to a revision) when it cannot be read.</summary>
    private static long? IfMatch(HttpContext http)
    {
        if (!http.Request.Headers.TryGetValue("If-Match", out var values) || values.Count == 0) return null;
        var raw = values.ToString().Trim();
        if (raw == "*") return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        return long.TryParse(raw.Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
    }

    private static void SetETag(HttpContext http, long revision) => http.Response.Headers.ETag = $"\"{revision}\"";

    internal static int StatusOf(string code) => code switch
    {
        "invalid_client_path" or "invalid_bandwidth_limit" or "invalid_name" or "invalid_schedule" or "invalid_filter" or "invalid_request" or "too_many_sources" or "parent_not_folder" or "invalid_path" or "invalid_batch" or "invalid_cursor" or "invalid_query" => StatusCodes.Status400BadRequest,
        "node_action_denied" or "superadmin_required" or "session_kind_not_allowed" or "interactive_session_required" or "job_not_authorized" or "run_not_manageable" or "user_not_manageable" or "device_settings_not_manageable" => StatusCodes.Status403Forbidden,
        "device_not_found" or "node_not_found" or "job_not_found" or "run_not_found" or "entry_not_found" or "pending_deletion_not_found" or "maintenance_kind_not_found" or "package_not_found" or "version_not_found" => StatusCodes.Status404NotFound,
        "device_not_active" or "job_name_taken" or "source_name_taken" or "job_limit_reached" or "device_root_in_trash" or "node_in_trash"
            or "device_root_nesting" or "job_disabled" or "job_target_unavailable" or "run_not_active" or "plan_closed" or "batch_id_reused" or "plan_incomplete" or "plan_not_finished" or "space_deleting" or "entry_not_replannable" or "pending_deletion_not_pending" or "confirmation_required" or "maintenance_already_running" => StatusCodes.Status409Conflict,
        "batch_too_large" or "plan_too_large" => StatusCodes.Status413PayloadTooLarge,
        "run_limit_exceeded" or "too_many_downloads" => StatusCodes.Status429TooManyRequests,
        "range_not_satisfiable" => StatusCodes.Status416RangeNotSatisfiable,
        "blob_missing" => StatusCodes.Status500InternalServerError,
        "quota_exceeded" => StatusCodes.Status507InsufficientStorage,
        "revision_mismatch" => StatusCodes.Status412PreconditionFailed,
        "revision_required" => StatusCodes.Status428PreconditionRequired,
        "backup_busy" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest,
    };

    /// <summary>Seconds a client is asked to wait after <c>503 backup_busy</c> (protocolo-backup.md section 5).</summary>
    internal const int BusyRetryAfterSeconds = 5;

    private sealed class RetryAfterResult(IResult inner, int seconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }

    /// <summary>Seconds a client is asked to wait after <c>429 run_limit_exceeded</c>: the window slides, so the next slot is within the hour.</summary>
    internal const int RunLimitRetryAfterSeconds = 3600;

    /// <summary>Seconds a client is asked to wait after <c>429 too_many_downloads</c>: a download of its own has to end.</summary>
    internal const int TooManyDownloadsRetryAfterSeconds = 5;

    internal static IResult Problem(string code, ClientPathIssue? clientPath = null)
    {
        var status = StatusOf(code);
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (clientPath is not null)
        {
            extensions["source"] = clientPath.Source;
            extensions["platform"] = clientPath.Platform;
            extensions["reason"] = clientPath.Reason;
        }
        var problem = Results.Problem(statusCode: status, title: code, extensions: extensions);
        return code switch
        {
            "backup_busy" => new RetryAfterResult(problem, BusyRetryAfterSeconds),
            "too_many_downloads" => new RetryAfterResult(problem, TooManyDownloadsRetryAfterSeconds),
            "run_limit_exceeded" => new RetryAfterResult(problem, RunLimitRetryAfterSeconds),
            _ => problem,
        };
    }
}
