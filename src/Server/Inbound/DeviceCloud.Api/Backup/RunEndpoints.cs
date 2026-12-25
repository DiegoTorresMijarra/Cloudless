using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>PWA view of a Run: the protocol <c>RunDto</c> plus its stats (issue 0127).</summary>
public sealed record RunDetailDto(Guid Id, Guid JobId, DeviceCloud.Contracts.Backup.V1.RunState State, DeviceCloud.Contracts.Backup.V1.PlanPhase? PlanPhase, int JobRevision,
    DateTimeOffset StartedAt, int AcceptedBatches, int AcceptedEntries,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? EndReason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FinishedAt, RunStats Stats);

public sealed record RunSummaryDto(Guid Id, string State, string? PlanPhase, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? EndReason, RunStats Stats);

public sealed record RunPageDto(IReadOnlyList<RunSummaryDto> Items, string? NextCursor);

public sealed record RunIssueDetailDto(string Source, string Path, string Code, string Severity);

public sealed record RunIssuesDto(IReadOnlyList<RunIssueDetailDto> Items, bool Truncated);

public sealed record DeviceStatusJobDto(Guid Id, string Name, LastRunDto? LastRun, DateTimeOffset? OverdueSince, DateTimeOffset? LastSuccessfulRunAt);

public sealed record DeviceStatusDto(DateTimeOffset? LastContactAt, int? ProtocolVersion, IReadOnlyList<DeviceStatusJobDto> Jobs,
    DeviceCloud.Backup.Contracts.DeviceBackupAgent? Agent = null, DateTimeOffset? ProtocolRejectedAt = null,
    string? LatestAgentVersion = null, bool UpdateAvailable = false);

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
                var principal = Principal(http);
                if (principal.SessionKind == SessionKind.Pwa)
                {
                    var detail = await useCase.GetDetailAsync(principal, id, Address(http), ct);
                    return detail.IsOk ? Results.Json(ToDetailDto(detail.Value!), ProtocolJson.Options) : JobEndpoints.Problem(detail.Code!);
                }
                var result = await useCase.GetAsync(principal, id, Address(http), ct);
                return result.IsOk ? Results.Json(ToDto(result.Value!, resumed: null), ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireCurrentPrincipal();

        routes.MapGet("/api/backup/jobs/{id:guid}/runs", async (Guid id, string? cursor, int? limit, HttpContext http, QueryRuns useCase, CancellationToken ct) =>
            {
                var result = await useCase.ListRunsAsync(Principal(http), id, cursor, limit, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var page = result.Value!;
                return Results.Json(new RunPageDto([.. page.Items.Select(i => new RunSummaryDto(i.Id, i.State, i.PlanPhase, i.StartedAt, i.FinishedAt, i.EndReason, ToStats(i.Stats)))], page.NextCursor),
                    ProtocolJson.Options);
            })
            .RequireManageSession("backup.runs.list");

        routes.MapGet("/api/backup/runs/{id:guid}/issues", async (Guid id, string? cursor, HttpContext http, QueryRuns useCase, CancellationToken ct) =>
            {
                var result = await useCase.GetIssuesAsync(Principal(http), id, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                return Results.Json(new RunIssuesDto([.. result.Value!.Items.Select(i => new RunIssueDetailDto(i.Source, i.Path, i.Code, i.Severity))], result.Value.Truncated),
                    ProtocolJson.Options);
            })
            .RequireManageSession("backup.runs.issues");

        routes.MapGet("/api/backup/devices/{deviceId:guid}/status", async (Guid deviceId, HttpContext http, QueryRuns useCase, CancellationToken ct) =>
            {
                var result = await useCase.GetDeviceStatusAsync(Principal(http), deviceId, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var v = result.Value!;
                return Results.Json(new DeviceStatusDto(v.LastContactAt, v.ProtocolVersion,
                    [.. v.Jobs.Select(j => new DeviceStatusJobDto(j.Id, j.Name,
                        j.LastRun is null ? null : new LastRunDto(j.LastRun.RunId, j.LastRun.State, j.LastRun.StartedAt, j.LastRun.FinishedAt), j.OverdueSince, j.LastSuccessfulRunAt))], v.Agent, v.ProtocolRejectedAt, v.LatestAgentVersion, v.UpdateAvailable),
                    ProtocolJson.Options);
            })
            .RequireManageSession("backup.devices.status");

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

        routes.MapPost("/api/backup/runs/{id:guid}/complete", async (Guid id, HttpContext http, CompleteRun useCase, CancellationToken ct) =>
            {
                CompleteRunRequest? body;
                try
                {
                    body = http.Request.HasJsonContentType()
                        ? await http.Request.ReadFromJsonAsync<CompleteRunRequest>(ProtocolJson.Options, ct)
                        : null;
                }
                catch (System.Text.Json.JsonException) { return JobEndpoints.Problem("invalid_request"); }
                var result = await useCase.CompleteAsync(Principal(http), id,
                    body?.ClientIssues?.Select(i => new ClientIssueInput(i?.Source!, i?.Path!, i?.Code!)).ToList(), Address(http), ct);
                return result.IsOk ? Results.Json(ToReport(result.Value!), ProtocolJson.Options) : JobEndpoints.Problem(result.Code!);
            })
            .RequireCurrentPrincipal();

        routes.MapPost("/api/backup/runs/{id:guid}/replans", async (Guid id, HttpContext http, ReplanEntry useCase, CancellationToken ct) =>
            {
                ReplanRequest? body;
                try { body = await http.Request.ReadFromJsonAsync<ReplanRequest>(ProtocolJson.Options, ct); }
                catch (System.Text.Json.JsonException) { body = null; }
                if (body is null) return JobEndpoints.Problem(JobErrorCodes.InvalidRequest);
                var result = await useCase.ExecuteAsync(Principal(http), id, new ReplanCommand(body.EntryId, body.Size, body.Mtime, body.Sha256), Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var r = result.Value!;
                return Results.Json(new ReplanResponse(r.Result, r.UploadId, r.Code), ProtocolJson.Options);
            })
            .RequireDeviceSession("runs.replans");

        routes.MapPost("/api/backup/runs/{id:guid}/manifest", async (Guid id, HttpContext http, SubmitManifestBatch useCase, IBackupSettings settings, CancellationToken ct) =>
            {
                if (http.Request.ContentLength > settings.Current.ManifestBatchMaxBytes) return JobEndpoints.Problem(JobErrorCodes.BatchTooLarge);
                ManifestBatchRequest? body;
                try
                {
                    using var buffer = new MemoryStream();
                    await CopyLimitedAsync(http.Request.Body, buffer, settings.Current.ManifestBatchMaxBytes, ct);
                    body = System.Text.Json.JsonSerializer.Deserialize<ManifestBatchRequest>(buffer.ToArray(), ProtocolJson.Options);
                }
                catch (BodyTooLargeException) { return JobEndpoints.Problem(JobErrorCodes.BatchTooLarge); }
                catch (System.Text.Json.JsonException) { body = null; }
                if (body?.Entries is null || body.Deletions is null) return JobEndpoints.Problem(JobErrorCodes.InvalidBatch);
                var command = new ManifestCommand(body.BatchId,
                    body.Entries.Select(e => new ManifestFile(e.Source, e.Path, e.Size, e.Mtime, e.Sha256)).ToList(),
                    body.Deletions.Select(d => new ManifestDeletion(d.Source, d.Path)).ToList());
                var result = await useCase.ExecuteAsync(Principal(http), id, command, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var r = result.Value!;
                return Results.Json(new ManifestBatchResponse(r.BatchId,
                    r.Entries.Select(e => new FileEntryResult(e.Index, e.EntryId, e.Result, e.UploadId, e.Code, e.Warnings)).ToList(),
                    r.Deletions.Select(d => new DeletionEntryResult(d.Index, d.EntryId, d.Result, d.Code)).ToList()), ProtocolJson.Options);
            })
            .RequireDeviceSession("runs.manifest");

        routes.MapPost("/api/backup/runs/{id:guid}/plan/close", async (Guid id, HttpContext http, ClosePlan useCase, CancellationToken ct) =>
            {
                ClosePlanRequest? body;
                try { body = http.Request.HasJsonContentType() ? await http.Request.ReadFromJsonAsync<ClosePlanRequest>(ProtocolJson.Options, ct) : null; }
                catch (System.Text.Json.JsonException) { body = null; }
                if (body is null) return JobEndpoints.Problem("invalid_request");
                var result = await useCase.ExecuteAsync(Principal(http), id, new ClosePlanCommand(body.BatchCount, body.EntryCount, body.DeletionCount), Address(http), ct);
                if (!result.IsOk) return CloseProblem(result);
                var v = result.Value!;
                var status = v.Phase == "uploading" ? StatusCodes.Status200OK : StatusCodes.Status202Accepted;
                return Results.Json(new ClosePlanResponse(v.Phase, v.Linked, v.Remaining, v.PendingUploads, v.ConvertedToUpload,
                    v.Deletions is { } d ? new DeletionSummary(d.Trashed, d.PendingConfirmation, d.NotFound) : null), ProtocolJson.Options, statusCode: status);
            })
            .RequireDeviceSession("runs.plan_close");

        routes.MapGet("/api/backup/runs/{id:guid}/uploads", async (Guid id, string? cursor, int? limit, HttpContext http, ListPendingUploads useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), id, cursor, limit, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var page = result.Value!;
                return Results.Json(new PendingUploadsResponse(
                    [.. page.Items.Select(i => new PendingUploadDto(i.EntryId, i.Source, i.Path, i.Size, ContentHash.Prefix + i.Sha256, i.UploadId))], page.NextCursor), ProtocolJson.Options);
            })
            .RequireDeviceSession("runs.uploads");
        return routes;
    }

    private static IResult CloseProblem(ClosePlanOutcome result)
    {
        var code = result.Code!;
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (result.Expected is { } expected) extensions["expected"] = new ClosePlanRequest(expected.BatchCount, expected.EntryCount, expected.DeletionCount);
        if (result.Received is { } received) extensions["received"] = new ClosePlanRequest(received.BatchCount, received.EntryCount, received.DeletionCount);
        if (result.Shortfalls is { } shortfalls)
            extensions["scopes"] = shortfalls.Select(s => new DeviceCloud.Contracts.Backup.V1.QuotaShortfall(s.Scope, s.RequiredBytes, s.AvailableBytes, s.MissingBytes)).ToList();
        if (extensions.Count == 1) return JobEndpoints.Problem(code);
        return Results.Problem(statusCode: JobEndpoints.StatusOf(code), title: code, extensions: extensions);
    }

    private sealed class BodyTooLargeException : Exception;

    private static async Task CopyLimitedAsync(Stream source, Stream target, int max, CancellationToken ct)
    {
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await source.ReadAsync(chunk, ct)) > 0)
        {
            if (target.Length + read > max) throw new BodyTooLargeException();
            await target.WriteAsync(chunk.AsMemory(0, read), ct);
        }
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    internal static RunReport ToReport(RunReportView v) => new(v.RunId, Parse<DeviceCloud.Contracts.Backup.V1.RunState>(v.State),
        new RunStats(v.Stats.Seen, v.Stats.Unchanged, v.Stats.Linked, v.Stats.Uploaded, v.Stats.UploadedBytes, v.Stats.LinkedBytes, v.Stats.Deleted, v.Stats.DeletionPending,
            v.Stats.DeletionNotFound, v.Stats.ErrorsByCode, v.Stats.WarningsByCode, v.Stats.SkippedChanging, v.Stats.NotUploaded, v.Stats.LateCommits),
        v.Issues.Select(i => new RunIssueDto(i.Path, i.Code, Parse<IssueSeverity>(i.Severity))).ToList());

    private static RunStats ToStats(RunStatsView v) => new(v.Seen, v.Unchanged, v.Linked, v.Uploaded, v.UploadedBytes, v.LinkedBytes, v.Deleted, v.DeletionPending,
        v.DeletionNotFound, v.ErrorsByCode, v.WarningsByCode, v.SkippedChanging, v.NotUploaded, v.LateCommits);

    private static RunDetailDto ToDetailDto(RunDetailView d)
    {
        var r = ToDto(d.Run, resumed: null);
        return new(r.Id, r.JobId, r.State, r.PlanPhase, r.JobRevision, r.StartedAt, r.AcceptedBatches, r.AcceptedEntries, r.EndReason, r.FinishedAt, ToStats(d.Stats));
    }

    private static T Parse<T>(string snake) where T : struct, Enum => Enum.Parse<T>(snake.Replace("_", "", StringComparison.Ordinal), ignoreCase: true);

    // The wire has no "done" phase (the plan is finished once the Run is uploading): it travels as null.
    internal static RunDto ToDto(RunView v, bool? resumed) => new(v.Id, v.JobId, Parse<DeviceCloud.Contracts.Backup.V1.RunState>(v.State),
        v.PlanPhase is null or "done" ? null : Parse<DeviceCloud.Contracts.Backup.V1.PlanPhase>(v.PlanPhase), v.JobRevision, v.StartedAt,
        v.AcceptedBatches, v.AcceptedEntries, resumed, v.EndReason, v.FinishedAt);
}
