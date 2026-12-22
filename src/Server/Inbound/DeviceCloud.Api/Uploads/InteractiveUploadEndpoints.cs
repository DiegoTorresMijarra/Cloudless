using DeviceCloud.Contracts.Backup.V1;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Api.Security;
using DeviceCloud.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Interactive;
using DeviceCloud.Ingest.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Uploads;

/// <summary>REST adapter of the interactive uploads (ingest.md 12.7). Only calls use cases.</summary>
public static class InteractiveUploadEndpoints
{
    private const string Operation = "ingest.interactive_uploads";
    private const int BusyRetryAfterSeconds = 5;

    public static IEndpointRouteBuilder MapInteractiveUploadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/uploads");
        group.MapPost("/interactive", RegisterAsync).RequireInteractiveSession(Operation);
        group.MapDelete("/interactive/{batchId:guid}", CancelBatchAsync).RequireInteractiveSession(Operation);
        group.MapPost("/{uploadId}/cancel", CancelUploadAsync).RequireInteractiveSession(Operation);
        group.MapGet("/limits", (ICurrentPrincipalAccessor principals, GetUploadLimits limits) => Results.Ok(limits.Execute(principals.Current!)))
            .RequireCurrentPrincipal();
        return app;
    }

    private static async Task<IResult> RegisterAsync(HttpContext http, ICurrentPrincipalAccessor principals, RegisterInteractiveUploads useCase)
    {
        RegisterBody? body = null;
        if (http.Request.HasJsonContentType())
        {
            try { body = await http.Request.ReadFromJsonAsync<RegisterBody>(ProtocolJson.Options, http.RequestAborted); }
            catch (JsonException) { }
        }

        if (body is null) return Problem(InteractiveRequestCodes.InvalidBatch);
        var items = body.Items?.Select(i => i is null
            ? null
            : new InteractiveItemRequest(i.ClientKey, i.RelativePath, i.Size, i.Mtime, i.NamePolicy, i.Sha256)).ToList();
        var result = await useCase.ExecuteAsync(new RegisterInteractiveCommand(principals.Current!, body.ParentNodeId, items), http.RequestAborted);

        if (result is RegisterInteractiveResult.Rejected rejected) return Problem(rejected.Code, rejected);
        var registered = (RegisterInteractiveResult.Registered)result;
        return Results.Json(new RegisteredBody(registered.BatchId, [.. registered.Items.Select(i =>
                new RegisteredItemBody(i.ClientKey, i.UploadId, i.ErrorCode is null ? null : new ItemError(i.ErrorCode)))]),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> CancelUploadAsync(
        string uploadId, HttpContext http, ICurrentPrincipalAccessor principals, CancelInteractiveUploads useCase) =>
        await useCase.CancelUploadAsync(principals.Current!, uploadId, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted)
            ? Results.NoContent()
            : Problem(InteractiveRequestCodes.UploadNotFound);

    private static async Task<IResult> CancelBatchAsync(
        Guid batchId, HttpContext http, ICurrentPrincipalAccessor principals, CancelInteractiveUploads useCase) =>
        await useCase.CancelBatchAsync(principals.Current!, batchId, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted)
            ? Results.NoContent()
            : Problem(InteractiveRequestCodes.UploadNotFound);

    private static int StatusOf(string code) => code switch
    {
        "node_action_denied" => StatusCodes.Status403Forbidden,
        "node_not_found" or InteractiveRequestCodes.UploadNotFound => StatusCodes.Status404NotFound,
        "node_in_trash" or "space_deleting" => StatusCodes.Status409Conflict,
        InteractiveRequestCodes.BatchTooLarge => StatusCodes.Status413PayloadTooLarge,
        InteractiveRequestCodes.TooManyRegisteredUploads => StatusCodes.Status429TooManyRequests,
        InteractiveRequestCodes.QuotaExceeded => StatusCodes.Status507InsufficientStorage,
        "storage_busy" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Problem(string code, RegisterInteractiveResult.Rejected? rejected = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (rejected?.Missing is { } shortfalls)
            extensions["scopes"] = shortfalls.Select(s => new DeviceCloud.Contracts.Backup.V1.QuotaShortfall(s.Scope, s.RequiredBytes, s.AvailableBytes, s.MissingBytes)).ToList();
        var problem = Results.Problem(statusCode: StatusOf(code), title: code, extensions: extensions);
        return code == "storage_busy" ? new RetryAfterResult(problem, BusyRetryAfterSeconds) : problem;
    }

    private sealed class RetryAfterResult(IResult inner, int seconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }

    private sealed record RegisterBody(Guid? ParentNodeId, List<ItemBody?>? Items);

    private sealed record ItemBody(string? ClientKey, string? RelativePath, long? Size, string? Mtime, string? NamePolicy, string? Sha256);

    private sealed record RegisteredBody(Guid BatchId, IReadOnlyList<RegisteredItemBody> Items);

    private sealed record RegisteredItemBody(
        string ClientKey,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UploadId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ItemError? Error);

    private sealed record ItemError(string Code);
}
