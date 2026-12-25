using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Api.Devices;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Status;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Upload;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace DeviceCloud.Unit.Tests.ProtocolSamples;

/// <summary>
/// The messages of <c>/api/uploads/{id}</c> and of the unlinking, which have no complete DTO in the contracts. The upload bodies are written
/// by the endpoints of the server (called by reflection, with fake use cases); state and result names come from the code of Ingest.
/// </summary>
internal static class ProtocolUploadSamples
{
    private const BindingFlags Hidden = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const string UploadId = "upl-0001";
    private static readonly Guid VersionId = new("01964f2a-7c00-7000-8000-000000000028");
    private static readonly Guid NodeId = new("01964f2a-7c00-7000-8000-000000000029");

    /// <summary>Wire names of the values of <c>DeviceCloud-Upload-Result</c>.</summary>
    public static IReadOnlyList<string> Results { get; } = [.. Enum.GetValues<UploadResult>().Select(ResultName)];

    /// <summary>The bodies of <c>GET /api/uploads/{id}</c>: every state, the results of a committed one and the errors.</summary>
    public static IReadOnlyList<JsonNode> Status()
    {
        var views = Enum.GetValues<UploadState>().Select(state =>
        {
            var name = StateName(state);
            var view = new UploadStatusView(UploadId, name, state == UploadState.Receiving ? 1_048_576 : 3_145_728, 3_145_728, null, null, null, null);
            return state switch
            {
                UploadState.PendingRetry => view with { Error = new UploadErrorView(ProtocolErrorCodes.BlobUnavailable, true) },
                UploadState.HashMismatch => view with { Error = new UploadErrorView(ProtocolErrorCodes.HashMismatch, false) },
                _ => view,
            };
        }).ToList();
        var committed = views.FindIndex(v => v.State == StateName(UploadState.Committed));
        var done = views[committed];
        views[committed] = done with { Result = Results[0], VersionId = VersionId, NodeId = NodeId, FinalName = "Niño (2).jpg", IsCurrent = true };
        views.InsertRange(committed + 1, Results.Skip(1).Select(r => done with { Result = r, VersionId = VersionId, NodeId = NodeId, IsCurrent = false }));

        return [.. views.Select(v => Invoke("GetAsync", new Uploads(TusOutcome<UploadStatusView>.Ok(v), null)).Body)];
    }

    /// <summary><c>POST /api/uploads/{id}/finalize</c>: 200 with the result, 202 while another finalization runs.</summary>
    public static IReadOnlyList<JsonNode> Finalize()
    {
        TusOutcome<FinalizedUpload>[] outcomes =
        [
            .. Results.Select(r => TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload(r, VersionId, NodeId))),
            TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload(Results[1], null, null)),
            TusOutcome<FinalizedUpload>.Fail(new TusFailure(TusErrorCodes.UploadFinalizing, StatusCodes.Status202Accepted)),
        ];
        return [.. outcomes.Select(o => Invoke("FinalizeAsync", new Uploads(null, o))).Select(r => (JsonNode)new JsonObject { ["status"] = r.Status, ["body"] = r.Body })];
    }

    /// <summary>
    /// <c>POST /api/devices/me/unlink</c>: the request is the type of the server; the 204 without body is repeated here (the endpoint is a
    /// lambda). Its 409 <c>device_not_active</c> is in <c>problems.json</c>.
    /// </summary>
    public static IReadOnlyList<JsonNode> Unlink() =>
    [
        .. new[] { false, true }.Select(revoke => (JsonNode)new JsonObject
        {
            ["request"] = JsonSerializer.SerializeToNode(new UnlinkDeviceRequest(revoke), JsonSerializerOptions.Web),
            ["status"] = StatusCodes.Status204NoContent,
            ["body"] = null,
        }),
    ];

    private static string StateName(UploadState state) =>
        (string)typeof(GetUploadStatus).GetMethod("StateName", Hidden)!.Invoke(null, [state])!;

    private static string ResultName(UploadResult result) =>
        (string)typeof(GetUploadStatus).Assembly.GetType("DeviceCloud.Ingest.Application.Status.UploadWire", throwOnError: true)!
            .GetMethod("Result", Hidden)!.Invoke(null, [result])!;

    // The fakes complete synchronously and the response is in memory, so nothing here ever waits.
    private static (int Status, JsonNode Body) Invoke(string endpoint, Uploads uploads)
    {
        using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IGetUploadStatus>(uploads).AddSingleton<IRetryFinalize>(uploads).AddSingleton<IHostApplicationLifetime>(uploads)
            .BuildServiceProvider();
        var body = new MemoryStream();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(IdentityClaims.Subject, NodeId.ToString()), new Claim(IdentityClaims.Kind, IdentityClaims.KindDevice),
                new Claim(IdentityClaims.Device, VersionId.ToString()),
            ], "sample")),
        };
        http.Response.Body = body;
        var method = typeof(UploadStatusEndpointExtensions).GetMethod(endpoint, Hidden)!;
        ((Task)method.Invoke(null, [http, UploadId])!).GetAwaiter().GetResult();
        return (http.Response.StatusCode, JsonNode.Parse(body.ToArray())!);
    }

    private sealed class Uploads(TusOutcome<UploadStatusView>? status, TusOutcome<FinalizedUpload>? finalize)
        : IGetUploadStatus, IRetryFinalize, IHostApplicationLifetime
    {
        public Task<TusOutcome<UploadStatusView>> GetAsync(TusCaller caller, string uploadId, CancellationToken ct) => Task.FromResult<TusOutcome<UploadStatusView>>(status!.Value);

        public Task<TusOutcome<FinalizedUpload>> RetryAsync(TusCaller caller, string uploadId, CancellationToken ct) => Task.FromResult<TusOutcome<FinalizedUpload>>(finalize!.Value);

        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }
}
