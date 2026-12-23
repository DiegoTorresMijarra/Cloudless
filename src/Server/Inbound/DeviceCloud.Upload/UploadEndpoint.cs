using System.Security.Claims;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Tus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using tusdotnet;
using tusdotnet.Models;
using tusdotnet.Models.Expiration;

namespace DeviceCloud.Upload;

public static class UploadEndpointExtensions
{
    public const string BasePath = "/uploads";

    /// <summary>
    /// The tus endpoint (ingest.md 6). It must be added after authentication and after the protocol version filter. A wrapper middleware
    /// goes in front of tusdotnet: it authenticates the Device Session, applies the PATCH gate and size limit, and turns refusals into Problem JSON with the wire code.
    /// </summary>
    public static IApplicationBuilder UseTusUploads(this IApplicationBuilder app) => app.UseWhen(
        // Only the verbs of the tus protocol: anything else (a GET) falls through to the reserved prefix 404.
        http => http.Request.Path.StartsWithSegments(BasePath, StringComparison.OrdinalIgnoreCase) && IsTusVerb(http.Request.Method),
        branch =>
        {
            branch.Use(Wrap);
            branch.UseTus(http => Task.FromResult(Configure(http)));
        });

    private static bool IsTusVerb(string method) =>
        HttpMethods.IsOptions(method) || HttpMethods.IsPost(method) || HttpMethods.IsHead(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    // One snapshot per request: the gate of the wrapper and the limits given to tusdotnet must not see different edits.
    private static readonly object SettingsKey = new();

    private static tusdotnet.Models.DefaultTusConfiguration Configure(HttpContext http)
    {
        var settings = (IngestSettingsSnapshot)http.Items[SettingsKey]!;
        var context = http.Items.TryGetValue(TusRequestContext.ItemsKey, out var c) ? (TusRequestContext)c! : new TusRequestContext(new TusCaller(Guid.Empty, Guid.Empty, null));
        return new tusdotnet.Models.DefaultTusConfiguration
        {
            UrlPath = BasePath,
            Store = new DeviceCloudTusStore(http.RequestServices.GetRequiredService<ITusUploads>(), context, http),
            // OPTIONS advertises Tus-Max-Size; on creation the use case refuses an oversized file with file_too_large (after the metadata checks, ingest.md 6.2), not tusdotnet with a plain-text 413.
            MaxAllowedUploadSizeInBytesLong = HttpMethods.IsPost(http.Request.Method) ? null : settings.MaxFileBytes,
            Expiration = new SlidingExpiration(settings.UploadInactivityExpiry),
            // With pipelines tusdotnet 2.13 loses the first 4 KiB of the body of a creation-with-upload before it reaches the store.
            UsePipelinesIfAvailable = false,
        };
    }

    private static async Task Wrap(HttpContext http, RequestDelegate next)
    {
        var uploads = http.RequestServices.GetRequiredService<ITusUploads>();
        var settings = http.RequestServices.GetRequiredService<IIngestSettings>().Current;
        http.Items[SettingsKey] = settings;
        IDisposable? lease = null;
        try
        {
            if (!HttpMethods.IsOptions(http.Request.Method))
            {
                var caller = await AuthenticateUploaderAsync(http);
                if (caller is null) return;
                // Kestrel would cut the body at 30 000 000 bytes, below MaxPatchBytes (ingest.md 6.2). No other limit is needed: the use case
                // reads at most MaxPatchBytes + 1 bytes and answers patch_too_large itself. Lifted only for /uploads and an authenticated uploader.
                if (HttpMethods.IsPatch(http.Request.Method) || HttpMethods.IsPost(http.Request.Method)) LiftBodyLimit(http);
                http.Items[TusRequestContext.ItemsKey] = new TusRequestContext(caller);

                // The body of a PATCH or of a creation-with-upload: refused before reading it when Content-Length declares it too large.
                if ((HttpMethods.IsPatch(http.Request.Method) || HttpMethods.IsPost(http.Request.Method)) && http.Request.ContentLength > settings.MaxPatchBytes)
                {
                    await WriteAsync(http, new TusFailure(TusErrorCodes.PatchTooLarge, StatusCodes.Status413PayloadTooLarge));
                    return;
                }

                if (HttpMethods.IsPatch(http.Request.Method))
                {
                    var gate = http.RequestServices.GetRequiredService<IUploadConcurrencyGate>();
                    lease = caller.DeviceId is { } deviceId
                        ? gate.TryEnter($"device:{deviceId}", settings.MaxConcurrentPatchesPerDevice)
                        : gate.TryEnter($"user:{caller.UserId}", settings.MaxConcurrentPatchesPerUser);
                    if (lease is null)
                    {
                        await WriteAsync(http, new TusFailure(TusErrorCodes.TooManyUploads, StatusCodes.Status429TooManyRequests, RetryAfterSeconds: 1));
                        return;
                    }
                }
            }
            await next(http);
            // The lease limits the simultaneous transfers: the finalization that follows (hash, Storage) does not count as one.
            lease?.Dispose();
            lease = null;
            if (TusRequestContext.Of(http) is { CreationRefusal: { } refusal })
                await WriteAsync(http, refusal);
            else if (TusRequestContext.Of(http) is { CompletedUploadId: { } completed } context && !http.Response.HasStarted)
                await FinalizeAsync(http, context, completed);
        }
        catch (TusRequestException e)
        {
            await WriteAsync(http, e.Failure);
        }
        catch (IngestBusyException)
        {
            await WriteAsync(http, new TusFailure(TusErrorCodes.StorageBusy, StatusCodes.Status503ServiceUnavailable, RetryAfterSeconds: 1));
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <summary>
    /// The last byte arrived: finalizes the upload (ingest.md 6.4). The work uses the lifetime of the application, not the request, so it goes on if the Device disconnects.
    /// Neither <c>OnFileComplete</c> nor the store can fail the request, so a refusal (460 included) rewrites the response here, before tusdotnet flushes it.
    /// </summary>
    private static async Task FinalizeAsync(HttpContext http, TusRequestContext context, string uploadId)
    {
        // A scope of its own: the request scope may hold stale tracked entities (a Device revoked meanwhile must be seen as such).
        await using var scope = http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var finalizer = scope.ServiceProvider.GetRequiredService<IUploadFinalizer>();
        var stopping = http.RequestServices.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping;
        var outcome = await finalizer.FinalizeAsync(uploadId, context.Caller, stopping);
        if (outcome.Failure is { } failure)
        {
            await WriteAsync(http, failure);
            return;
        }
        http.Response.Headers["DeviceCloud-Upload-Result"] = outcome.Value!.Result;
    }

    private static void LiftBodyLimit(HttpContext http)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
    }

    /// <summary>
    /// Authenticates the uploader of the request: a Device Session (backup uploads) or a Pwa Session (interactive uploads, ingest.md 12.4). Anonymous gets 401;
    /// any other principal gets 403 device_session_required (and an audit record).
    /// Returns null when the response has been written. Shared with the REST endpoints of <see cref="UploadStatusEndpointExtensions"/>.
    /// </summary>
    internal static async Task<TusCaller?> AuthenticateUploaderAsync(HttpContext http)
    {
        var user = http.User;
        if (user.Identity is not { IsAuthenticated: true } || !Guid.TryParse(user.FindFirstValue(IdentityClaims.Subject), out var userId))
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return null;
        }
        var address = http.Connection.RemoteIpAddress?.ToString();
        var kind = user.FindFirstValue(IdentityClaims.Kind);
        if (kind == IdentityClaims.KindDevice && Guid.TryParse(user.FindFirstValue(IdentityClaims.Device), out var deviceId))
            return new TusCaller(deviceId, userId, address);
        if (kind == IdentityClaims.KindPwa)
        {
            // Informative only: authorization reads the role from the database again (identity.md 3.4).
            var role = user.FindFirstValue(IdentityClaims.Role) switch { "superadmin" => GlobalRole.Superadmin, "admin" => GlobalRole.Admin, _ => GlobalRole.User };
            return new TusCaller(null, userId, address, role);
        }

        var principalId = kind == IdentityClaims.KindToken && Guid.TryParse(user.FindFirstValue(IdentityClaims.Token), out var token) ? token : userId;
        await http.RequestServices.GetRequiredService<ITusUploads>().RecordDeviceSessionDeniedAsync(
            kind == IdentityClaims.KindToken ? "token" : "user", principalId, userId, $"{http.Request.Method} uploads", address, http.RequestAborted);
        await WriteAsync(http, new TusFailure(TusErrorCodes.DeviceSessionRequired, StatusCodes.Status403Forbidden));
        return null;
    }

    internal static Task WriteFailureAsync(HttpContext http, TusFailure failure) => WriteAsync(http, failure);

    private static async Task WriteAsync(HttpContext http, TusFailure failure)
    {
        if (http.Response.HasStarted) return;
        http.Response.Clear();
        http.Response.StatusCode = failure.Status;
        // Every response of the tus protocol carries its version (the client reads it on errors too).
        http.Response.Headers["Tus-Resumable"] = "1.0.0";
        if (failure.RetryAfterSeconds is { } retry) http.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (failure.Code is null) return; // the plain tus 409 of an offset mismatch has no body
        http.Response.Headers["Upload-Error"] = failure.Code;
        if (failure.ResourceId is { } id) http.Response.Headers.Location = $"{BasePath}/{id}";
        var extensions = new Dictionary<string, object?> { ["code"] = failure.Code };
        if (failure.Field is not null) extensions["field"] = failure.Field;
        await Results.Problem(statusCode: failure.Status, title: failure.Code, extensions: extensions).ExecuteAsync(http);
    }
}
