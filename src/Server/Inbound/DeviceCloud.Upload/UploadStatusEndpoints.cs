using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Status;
using DeviceCloud.Ingest.Application.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DeviceCloud.Upload;

public static class UploadStatusEndpointExtensions
{
    public const string BasePath = "/api/uploads";

    /// <summary>REST side of the uploads (ingest.md 7.2): the state of an upload and the retry of its finalization.</summary>
    public static IEndpointRouteBuilder MapUploadStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BasePath + "/{uploadId}", GetAsync);
        app.MapPost(BasePath + "/{uploadId}/finalize", FinalizeAsync);
        return app;
    }

    private static async Task GetAsync(HttpContext http, string uploadId)
    {
        var caller = await UploadEndpointExtensions.AuthenticateUploaderAsync(http);
        if (caller is null) return;
        var outcome = await http.RequestServices.GetRequiredService<IGetUploadStatus>().GetAsync(caller, uploadId, http.RequestAborted);
        if (outcome.Failure is { } failure)
        {
            await UploadEndpointExtensions.WriteFailureAsync(http, failure);
            return;
        }
        var v = outcome.Value!;
        var body = new Dictionary<string, object?> { ["uploadId"] = v.UploadId, ["state"] = v.State, ["offset"] = v.Offset, ["size"] = v.Size };
        if (v.Result is not null) body["result"] = v.Result;
        if (v.VersionId is not null) body["versionId"] = v.VersionId;
        if (v.NodeId is not null) body["nodeId"] = v.NodeId;
        if (v.FinalName is not null) body["finalName"] = v.FinalName;
        if (v.IsCurrent is not null) body["isCurrent"] = v.IsCurrent;
        if (v.Error is not null) body["error"] = new { code = v.Error.Code, retryable = v.Error.Retryable };
        await Results.Json(body).ExecuteAsync(http);
    }

    private static async Task FinalizeAsync(HttpContext http, string uploadId)
    {
        var caller = await UploadEndpointExtensions.AuthenticateUploaderAsync(http);
        if (caller is null) return;
        // Its own scope and the lifetime of the application, like the finalization after the last PATCH: the work goes on if the Device disconnects.
        await using var scope = http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var stopping = http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var outcome = await scope.ServiceProvider.GetRequiredService<IRetryFinalize>().RetryAsync(caller, uploadId, stopping);
        if (outcome.Failure is { } failure)
        {
            if (failure.Code == TusErrorCodes.UploadFinalizing)
            {
                http.Response.StatusCode = StatusCodes.Status202Accepted;
                await Results.Json(new { state = "finalizing" }, statusCode: StatusCodes.Status202Accepted).ExecuteAsync(http);
                return;
            }
            await UploadEndpointExtensions.WriteFailureAsync(http, failure);
            return;
        }
        await Results.Json(new { result = outcome.Value!.Result, versionId = outcome.Value.VersionId }).ExecuteAsync(http);
    }
}
