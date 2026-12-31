using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Api.Backup;
using DeviceCloud.Api.Devices;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Upload;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Unit.Tests.ProtocolSamples;

internal sealed record ProblemSample(
    string Code, int ExpectedStatus, int Status, string ContentType, IReadOnlyList<KeyValuePair<string, string>> Headers, JsonObject Body);

/// <summary>
/// The error responses of the protocol, written by the code of the server that writes them (called by reflection where it is not public).
/// Only <c>protocol_unsupported</c>, <c>rate_limited</c> and <c>device_session_required</c> of the backup routes are written inline in a
/// middleware or filter, so they are repeated here.
/// </summary>
internal static class ProtocolProblemSamples
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;

    public static async Task<IReadOnlyList<ProblemSample>> BuildAsync()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var samples = new List<ProblemSample>();

        async Task Add(string code, int expected, Func<HttpContext, Task> write)
        {
            var body = new MemoryStream();
            var http = new DefaultHttpContext { RequestServices = services };
            http.Response.Body = body;
            await write(http);
            var headers = http.Response.Headers
                .Where(h => h.Key is not ("Content-Type" or "Content-Length"))
                .OrderBy(h => h.Key, StringComparer.Ordinal)
                .Select(h => KeyValuePair.Create(h.Key, h.Value.ToString()))
                .ToList();
            samples.Add(new(code, expected, http.Response.StatusCode, http.Response.ContentType!, headers, JsonNode.Parse(body.ToArray())!.AsObject()));
        }

        await Add(ProtocolErrorCodes.ProtocolUnsupported, 426, http =>
        {
            http.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            http.Response.Headers[ProtocolHeaders.ProtocolMin] = ProtocolVersions.Minimum.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers[ProtocolHeaders.ProtocolMax] = ProtocolVersions.Current.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers.Upgrade = $"DeviceCloud-Protocol/{ProtocolVersions.Current}";
            return http.Response.WriteAsJsonAsync(
                new ProtocolUnsupportedProblem(ProtocolErrorCodes.ProtocolUnsupported, ProtocolVersions.Minimum, ProtocolVersions.Current),
                ProtocolJson.Options, "application/json");
        });
        await Add(ProtocolErrorCodes.DeviceSessionRequired, 403, Results.Problem(statusCode: 403, title: "A Device Session is required",
            extensions: new Dictionary<string, object?> { ["code"] = ProtocolErrorCodes.DeviceSessionRequired }).ExecuteAsync);
        await Add(ProtocolErrorCodes.RateLimited, 429, http =>
        {
            http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            http.Response.Headers.RetryAfter = "12";
            return http.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Extensions = { ["code"] = ProtocolErrorCodes.RateLimited },
            }, (JsonSerializerOptions?)null, "application/problem+json");
        });

        // The Backup endpoints: status and Retry-After are decided by JobEndpoints.Problem.
        var problem = typeof(JobEndpoints).GetMethod("Problem", Hidden)!;
        (string Code, int Status)[] backup =
        [
            (ProtocolErrorCodes.RunLimitExceeded, 429), (ProtocolErrorCodes.JobNotFound, 404), (ProtocolErrorCodes.RunNotFound, 404),
            (ProtocolErrorCodes.EntryNotFound, 404), (ProtocolErrorCodes.JobDisabled, 409), (ProtocolErrorCodes.JobTargetUnavailable, 409),
            (ProtocolErrorCodes.JobNotAuthorized, 403), (ProtocolErrorCodes.RunNotActive, 409), (ProtocolErrorCodes.PlanClosed, 409),
            (ProtocolErrorCodes.PlanNotFinished, 409), (ProtocolErrorCodes.BatchIdReused, 409), (ProtocolErrorCodes.BatchTooLarge, 413),
            (ProtocolErrorCodes.PlanTooLarge, 413), (ProtocolErrorCodes.SpaceDeleting, 409), (ProtocolErrorCodes.InvalidBatch, 400),
            (ProtocolErrorCodes.EntryNotReplannable, 409), (ProtocolErrorCodes.BackupBusy, 503),
            ("session_kind_not_allowed", 403), ("invalid_request", 400), ("invalid_path", 400), ("invalid_cursor", 400), ("invalid_at", 400),
            ("not_a_file", 400), ("node_not_found", 404), ("package_not_found", 404),
            (RestoreErrorCodes.VersionNotFound, 404), (RestoreErrorCodes.RangeNotSatisfiable, 416),
            (RestoreErrorCodes.TooManyDownloads, 429), (RestoreErrorCodes.BlobMissing, 500),
        ];
        foreach (var (code, status) in backup)
            await Add(code, status, ((IResult)problem.Invoke(null, [code, null])!).ExecuteAsync);

        // plan_incomplete and quota_exceeded of a plan carry their own extensions.
        var close = typeof(RunEndpoints).GetMethod("CloseProblem", Hidden)!;
        (ClosePlanOutcome Outcome, int Status)[] closes =
        [
            (new(null, ProtocolErrorCodes.PlanIncomplete, new PlanCounts(3, 5000, 2), new PlanCounts(2, 4000, 2)), 409),
            (new(null, ProtocolErrorCodes.QuotaExceeded, Shortfalls: [new ShortfallView("space", 5_000_000_000, 1_000_000_000, 4_000_000_000)]), 507),
        ];
        foreach (var (outcome, status) in closes)
            await Add(outcome.Code!, status, ((IResult)close.Invoke(null, [outcome])!).ExecuteAsync);

        // The tus endpoint and the upload routes: the status travels in the failure that Ingest builds.
        var writeFailure = typeof(UploadEndpointExtensions).GetMethod("WriteFailureAsync", Hidden)!;
        const string UploadId = "01964f2a-7c00-7000-8000-0000000000a1";
        (TusFailure Failure, int Status)[] tus =
        [
            (new(TusErrorCodes.UploadNotFound, 404), 404),
            (new(TusErrorCodes.UploadNotReady, 409), 409),
            (new(TusErrorCodes.UploadInProgress, 409, ResourceId: UploadId), 409),
            (new(TusErrorCodes.UploadGone, 410), 410),
            (new(TusErrorCodes.UploadFinalizing, 409), 409),
            (new(TusErrorCodes.UploadNotReceived, 409), 409),
            (new(TusErrorCodes.UploadMetadataMissing, 400, TusMetadataKeys.Sha256), 400),
            (new(TusErrorCodes.UploadMetadataMismatch, 400, TusMetadataKeys.NodePath), 400),
            (new(TusErrorCodes.UploadLengthMismatch, 400, TusMetadataKeys.Size), 400),
            (new(TusErrorCodes.FileTooLarge, 413), 413),
            (new(TusErrorCodes.PatchTooLarge, 413), 413),
            (new(TusErrorCodes.TooManyOpenUploads, 429), 429),
            (new(TusErrorCodes.TooManyUploads, 429, RetryAfterSeconds: 1), 429),
            (new(TusErrorCodes.DeviceStagingLimit, 429), 429),
            (new(TusErrorCodes.StagingFull, 503, RetryAfterSeconds: 30), 503),
            (new(TusErrorCodes.StorageBusy, 503, RetryAfterSeconds: 1), 503),
            (new(TusErrorCodes.BlobUnavailable, 503, RetryAfterSeconds: 30), 503),
            (new(TusErrorCodes.HashMismatch, 460), 460),
            (new(TusErrorCodes.NodeActionDenied, 403), 403),
            (new(TusErrorCodes.QuotaExceeded, 507), 507),
            (new(TusErrorCodes.NameConflict, 409), 409),
            (new(TusErrorCodes.NodeInTrash, 409), 409),
            (new(TusErrorCodes.DeviceSessionRequired, 403), 403),
        ];
        foreach (var (failure, status) in tus)
            await Add(failure.Code!, status, http => (Task)writeFailure.Invoke(null, [http, failure])!);

        // Unlinking (identity.md 13.1) answers through the problem writer of the administration endpoints.
        var identity = typeof(DeviceEndpoints).Assembly.GetType("DeviceCloud.Api.Admin.ProblemResults", throwOnError: true)!.GetMethod("From")!;
        await Add(IdentityErrorCodes.DeviceNotActive, 409, ((IResult)identity.Invoke(null, [IdentityErrorCodes.DeviceNotActive, null, null, null, null])!).ExecuteAsync);

        return samples;
    }
}
