using DeviceCloud.Identity.Contracts;
using System.Globalization;
using System.Text;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Api.Storage;

/// <summary>Who uploaded a Version (storage.md 9.2): <c>type</c> is <c>user</c>, <c>device</c> or <c>token</c>.</summary>
public sealed record VersionAuthorDto(string Type, Guid Id, Guid UserId);

/// <summary>A Version in <c>GET /api/nodes/{id}/versions</c>.</summary>
public sealed record VersionResponse(
    Guid Id, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, VersionAuthorDto UploadedBy, Guid? DeviceId, bool IsCurrent, Guid? RestoredFromVersionId)
{
    public static VersionResponse From(FileVersionView v) =>
        new(v.Id, v.Size, v.SourceMTime, v.UploadedAt, new VersionAuthorDto(v.UploadedBy.Type, v.UploadedBy.Id, v.UploadedBy.UserId), v.DeviceId, v.IsCurrent, v.RestoredFromVersionId);
}

/// <summary>Body of <c>DELETE /api/nodes/{id}/versions/{versionId}</c>: deleting a Version is irreversible and must be confirmed.</summary>
public sealed record DeleteVersionRequest(bool Confirm);

/// <summary>Answer of <c>POST /api/nodes/{id}/versions/{versionId}/restore</c>: the new current Version.</summary>
public sealed record RestoredVersionResponse(Guid VersionId);

/// <summary>HTTP syntax of the content download: the single <c>Range</c> of RFC 9110 and the <c>Content-Disposition</c> of RFC 6266 / 8187.</summary>
public static class ContentHttp
{
    /// <summary>
    /// <c>bytes=first-last</c>, <c>bytes=first-</c> or <c>bytes=-suffix</c>. Anything else (another unit, several ranges, invalid syntax) is ignored and the
    /// whole content is served, as RFC 9110 14.2 allows: there is no <c>multipart/byteranges</c> (decision of issue 0057).
    /// </summary>
    public static ContentRangeRequest? ParseRange(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
            return null;
        var value = header.Trim();
        const string unit = "bytes=";
        if (!value.StartsWith(unit, StringComparison.OrdinalIgnoreCase) || value.Contains(','))
            return null;
        var spec = value[unit.Length..].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0)
            return null;
        var (from, to) = (spec[..dash].Trim(), spec[(dash + 1)..].Trim());
        if (from.Length == 0)
            return TryNumber(to, out var suffix) ? new ContentRangeRequest(null, null, suffix) : null;
        if (!TryNumber(from, out var first))
            return null;
        if (to.Length == 0)
            return new ContentRangeRequest(first, null, null);
        return TryNumber(to, out var last) && last >= first ? new ContentRangeRequest(first, last, null) : null;
    }

    private static bool TryNumber(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// <c>attachment|inline; filename="&lt;ASCII&gt;"; filename*=UTF-8''&lt;encoded&gt;</c> (storage.md 12.4). The ASCII name cannot inject headers
    /// (<see cref="AsciiFileName"/>); the star form carries the original name.
    /// </summary>
    public static string ContentDisposition(string fileName, DownloadDisposition disposition = DownloadDisposition.Attachment)
    {
        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(fileName))
        {
            if (b < 0x80 && IsAttrChar((char)b))
                encoded.Append((char)b);
            else
                encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        var type = disposition == DownloadDisposition.Inline ? "inline" : "attachment";
        return $"{type}; filename=\"{AsciiFileName.Sanitize(fileName)}\"; filename*=UTF-8''{encoded}";
    }

    /// <summary>
    /// The headers of everything that serves the content of a File, whatever the status (storage.md 12.4). Only the inline PDF goes without
    /// <c>sandbox</c>: the viewer of the browser does not work inside one.
    /// </summary>
    public static void ApplySecurityHeaders(HttpResponse response, string fileName, string contentType = OpaqueType, DownloadDisposition disposition = DownloadDisposition.Attachment)
    {
        var sandbox = disposition == DownloadDisposition.Inline && contentType == "application/pdf" ? "" : "; sandbox";
        response.Headers.ContentDisposition = ContentDisposition(fileName, disposition);
        ApplyBaseHeaders(response, sandbox);
    }

    private static void ApplyBaseHeaders(HttpResponse response, string sandbox)
    {
        response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'self'" + sandbox;
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.CacheControl = "private, no-store";
    }

    /// <summary>
    /// The default of the content routes, set before they run, so that their error answers (404, 400, 500...; not the 401 of the authentication middleware) carry the same headers as the content.
    /// A result that serves content sets its own on top.
    /// </summary>
    internal static RouteHandlerBuilder WithContentSecurityHeaders(this RouteHandlerBuilder route) =>
        route.AddEndpointFilter((context, next) =>
        {
            ApplyBaseHeaders(context.HttpContext.Response, "; sandbox");
            return next(context);
        });

    /// <summary>A thumbnail only needs <c>nosniff</c> (storage.md 12.4), on every answer.</summary>
    internal static RouteHandlerBuilder WithNoSniff(this RouteHandlerBuilder route) =>
        route.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            return next(context);
        });

    public const string OpaqueType = "application/octet-stream";

    // attr-char of RFC 8187: ALPHA / DIGIT / "!" / "#" / "$" / "&" / "+" / "-" / "." / "^" / "_" / "`" / "|" / "~"
    private static bool IsAttrChar(char c) => char.IsAsciiLetterOrDigit(c) || "!#$&+-.^_`|~".Contains(c);
}

/// <summary>Writes the stream of a Blob straight to the response (never buffered) and disposes the download when it ends.</summary>
public sealed class ContentStreamResult(
    ContentDownload download, string contentType = ContentHttp.OpaqueType, DownloadDisposition disposition = DownloadDisposition.Attachment) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        await using (download)
        {
            var response = http.Response;
            response.StatusCode = download.IsPartial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
            response.ContentType = contentType;
            response.ContentLength = download.Length;
            response.Headers.ETag = $"\"{download.Hash}\"";
            response.Headers.AcceptRanges = "bytes";
            ContentHttp.ApplySecurityHeaders(response, download.FileName, contentType, disposition);
            if (download.IsPartial)
                response.Headers.ContentRange = $"bytes {download.Offset}-{download.Offset + download.Length - 1}/{download.TotalSize}";
            if (!HttpMethods.IsHead(http.Request.Method))
                await download.Content.CopyToAsync(response.Body, http.RequestAborted);
        }
    }
}

/// <summary>The <c>416</c> of a content, with the same headers as the content.</summary>
internal sealed class RangeNotSatisfiableResult(RangeNotSatisfiableException error) : IResult
{
    public Task ExecuteAsync(HttpContext http)
    {
        ContentHttp.ApplySecurityHeaders(http.Response, error.FileName, error.ContentType, error.Disposition);
        http.Response.Headers.ContentRange = $"bytes */{error.Size}";
        return StorageProblemResults.From(error.Code, error.Extensions).ExecuteAsync(http);
    }
}

/// <summary>
/// The answer to every failure of a ticket: always the same bytes, with nothing of the request (not even a trace id), so that an expired ticket
/// cannot be told from an invented one.
/// </summary>
internal sealed class ContentTicketInvalidResult : IResult
{
    private const string Body = """{"title":"content_ticket_invalid","status":404,"code":"content_ticket_invalid"}""";

    public Task ExecuteAsync(HttpContext http)
    {
        var response = http.Response;
        response.StatusCode = StatusCodes.Status404NotFound;
        response.ContentType = "application/problem+json";
        response.Headers.CacheControl = "private, no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        return HttpMethods.IsHead(http.Request.Method) ? Task.CompletedTask : response.WriteAsync(Body, http.RequestAborted);
    }
}

/// <summary>Writes the WebP of a thumbnail (issue 0066). The ETag is the hash of the WebP; it is private to the user because the access is checked per request.</summary>
public sealed class ThumbnailStreamResult(ThumbnailDownload download) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        await using (download)
        {
            var response = http.Response;
            var etag = $"\"{download.Hash}\"";
            response.Headers.ETag = etag;
            // The access is checked on every request, so the browser may keep the image but must ask before using it (a 304 costs no bytes).
            response.Headers.CacheControl = "private, no-cache";
            response.Headers.XContentTypeOptions = "nosniff";
            if (download.NotModified)
            {
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "image/webp";
            if (download.Length > 0)
                response.ContentLength = download.Length;
            await download.Content.CopyToAsync(response.Body, http.RequestAborted);
        }
    }
}

internal static class ThumbnailHttp
{
    /// <summary>True when <c>If-None-Match</c> is <c>*</c> or lists the ETag of <paramref name="hash"/>; weak validators (<c>W/</c>) count (RFC 9110, weak comparison).</summary>
    public static bool Matches(string? ifNoneMatch, string hash)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch))
            return false;
        foreach (var raw in ifNoneMatch.Split(','))
        {
            var tag = raw.Trim();
            if (tag == "*")
                return true;
            if (tag.StartsWith("W/", StringComparison.Ordinal))
                tag = tag[2..];
            if (tag == $"\"{hash}\"")
                return true;
        }
        return false;
    }
}

/// <summary>Body of <c>POST /api/nodes/{id}/content-tickets</c>: <c>disposition</c> is <c>inline</c> or <c>attachment</c>.</summary>
public sealed record CreateContentTicketRequest(Guid? VersionId, string? Disposition);

/// <summary>A content ticket: <see cref="Url"/> carries it and is used without <c>Authorization</c>. <see cref="ExpiresAt"/> is the latest it can live.</summary>
public sealed record ContentTicketResponse(string Url, string Disposition, string ContentType, DateTimeOffset ExpiresAt);

/// <summary>A ZIP ticket (storage.md 12.5): <see cref="Url"/> carries it and is used without <c>Authorization</c>.</summary>
public sealed record ZipTicketResponse(string Url, long FileCount, long TotalBytes, DateTimeOffset ExpiresAt);

/// <summary>
/// Writes a folder as a ZIP straight to the response, without <c>Content-Length</c> or ranges. A failure in the middle aborts the connection, so
/// that the client cannot take what it got for a complete archive.
/// </summary>
internal sealed class ZipStreamResult(ZipDownload zip, Func<CancellationToken, Task<bool>> stillAllowed, ILogger logger) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        using (zip)
        {
            var response = http.Response;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/zip";
            ContentHttp.ApplySecurityHeaders(response, zip.Ticket.FileName, "application/zip", DownloadDisposition.Attachment);
            if (HttpMethods.IsHead(http.Request.Method))
                return;
            try
            {
                await response.StartAsync(http.RequestAborted);
                // The headers go out at once: the first Blob may take long to open.
                await response.Body.FlushAsync(http.RequestAborted);
                await zip.WriteAsync(response.Body, stillAllowed, http.RequestAborted);
            }
            catch (Exception) when (http.RequestAborted.IsCancellationRequested)
            {
                http.Abort(); // the client is gone: nothing to report
            }
            catch (BlobMissingException e)
            {
                logger.LogError(e.EngineError, "The Blob {Hash} of Version {VersionId} is missing from the engine.", e.Hash, e.VersionId);
                http.Abort();
            }
            catch (ZipRevokedException)
            {
                logger.LogInformation("The ZIP of Node {NodeId} was cut: the access was revoked.", zip.Ticket.RootNodeId);
                http.Abort();
            }
            catch (Exception e)
            {
                logger.LogError(e, "The ZIP of Node {NodeId} could not be written.", zip.Ticket.RootNodeId);
                http.Abort();
            }
        }
    }
}

public static class ContentEndpoints
{
    public static IEndpointRouteBuilder MapContentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/nodes/{id:guid}/content", (Guid id, Guid? versionId, ICurrentPrincipalAccessor accessor, NodeContent content, ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                try
                {
                    var range = ContentHttp.ParseRange(http.Request.Headers.Range.ToString());
                    if (range is not null && http.Request.Headers.IfRange.ToString() is { Length: > 0 } ifRange)
                        range = range with { IfRange = ifRange };
                    var download = await content.DownloadAsync(accessor.Current!, id, versionId, range, Source(http), ct);
                    return new ContentStreamResult(download);
                }
                catch (BlobMissingException e)
                {
                    // The client only gets the code; the hash, the Version and the engine error stay in the log (and in the audit).
                    loggers.CreateLogger("DeviceCloud.Storage.Content").LogError(e.EngineError, "The Blob {Hash} of Version {VersionId} of Node {NodeId} is missing from the engine.", e.Hash, e.VersionId, id);
                    throw;
                }
                catch (RangeNotSatisfiableException e)
                {
                    return new RangeNotSatisfiableResult(e);
                }
            })).WithContentSecurityHeaders().RequireCurrentPrincipal().HideUnreadable();

        MapContentTickets(routes);

        routes.MapGet("/api/nodes/{id:guid}/thumbnail", (Guid id, string? size, Guid? versionId, ICurrentPrincipalAccessor accessor, NodeThumbnails thumbnails, ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var which = (size ?? "m").ToLowerInvariant() switch { "s" => (ThumbnailSize?)ThumbnailSize.S, "m" => ThumbnailSize.M, _ => null };
                if (which is null)
                    return StorageProblemResults.From("invalid_thumbnail_size");
                try
                {
                    return new ThumbnailStreamResult(await thumbnails.GetAsync(accessor.Current!, id, which.Value, versionId, Source(http), ct, hash => ThumbnailHttp.Matches(http.Request.Headers.IfNoneMatch.ToString(), hash)));
                }
                catch (BlobMissingException e)
                {
                    loggers.CreateLogger("DeviceCloud.Storage.Content").LogError(e.EngineError, "The thumbnail Blob {Hash} of Node {NodeId} is missing from the engine.", e.Hash, id);
                    throw;
                }
            })).WithNoSniff().RequireCurrentPrincipal().HideUnreadable();

        routes.MapGet("/api/nodes/{id:guid}/versions", (Guid id, ICurrentPrincipalAccessor accessor, NodeContent content, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok((await content.ListVersionsAsync(accessor.Current!, id, Source(http), ct)).Select(VersionResponse.From)))).RequireCurrentPrincipal().HideUnreadable();

        routes.MapPost("/api/nodes/{id:guid}/versions/{versionId:guid}/restore", (Guid id, Guid versionId, ICurrentPrincipalAccessor accessor, VersionManagement management, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                // A restore destroys only if the policy drops a Version: a client that must be approved gets the restore that does not (Q160).
                var principal = accessor.Current!;
                var restored = principal.MustApproveOutOfBand()
                    ? await management.RestoreWithoutLossAsync(principal, id, versionId, Source(http), ct, refuseDeviceRoot: false)
                    : await management.RestoreAsync(principal, id, versionId, Source(http), ct);
                if (restored is null)
                    return OutOfBandApprovalRule.Refusal();

                return Results.Created($"/api/nodes/{restored.NodeId}/versions", new RestoredVersionResponse(restored.VersionId));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapDelete("/api/nodes/{id:guid}/versions/{versionId:guid}", (Guid id, Guid versionId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] DeleteVersionRequest? request, bool? confirm, ICurrentPrincipalAccessor accessor, VersionManagement management, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await management.DeleteAsync(accessor.Current!, id, versionId, request?.Confirm ?? confirm ?? false, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal().RequireApprovalForNode().HideUnreadable();

        return routes;
    }

    private static void MapContentTickets(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/nodes/{id:guid}/content-tickets", (Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CreateContentTicketRequest? request, ICurrentPrincipalAccessor accessor, ContentTickets tickets, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var disposition = request?.Disposition switch { "inline" => (DownloadDisposition?)DownloadDisposition.Inline, "attachment" => DownloadDisposition.Attachment, _ => null };
                if (disposition is null)
                    return StorageProblemResults.From("invalid_request");
                var issued = await tickets.IssueAsync(accessor.Current!, id, request!.VersionId, disposition.Value, Source(http), ct);
                var url = $"/api/content/{issued.Ticket}";
                http.Response.Headers.CacheControl = "private, no-store";
                return Results.Json(new ContentTicketResponse(url, issued.Disposition == DownloadDisposition.Inline ? "inline" : "attachment", issued.ContentType, issued.ExpiresAt),
                    statusCode: StatusCodes.Status201Created);
            })).RequireInteractiveSession("storage.content_ticket").HideUnreadable();

        routes.MapPost("/api/nodes/{id:guid}/zip-tickets", (Guid id, ICurrentPrincipalAccessor accessor, ZipDownloads zips, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var issued = await zips.IssueAsync(accessor.Current!, id, Source(http), ct);
                http.Response.Headers.CacheControl = "private, no-store";
                return Results.Json(new ZipTicketResponse($"/api/content/{issued.Ticket}", issued.FileCount, issued.TotalBytes, issued.ExpiresAt),
                    statusCode: StatusCodes.Status201Created);
            })).RequireInteractiveSession("storage.zip_ticket").HideUnreadable();

        // Anonymous on purpose: the ticket is the credential (a <video> sends no Authorization). No HideUnreadable: every failure is the same 404.
        routes.MapMethods("/api/content/{ticket}", [HttpMethods.Get, HttpMethods.Head], (string ticket, ContentTickets tickets, ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var headersOnly = HttpMethods.IsHead(http.Request.Method);
                var range = headersOnly ? null : ContentHttp.ParseRange(http.Request.Headers.Range.ToString());
                if (range is not null && http.Request.Headers.IfRange.ToString() is { Length: > 0 } ifRange)
                    range = range with { IfRange = ifRange };
                try
                {
                    var content = await tickets.OpenAsync(ticket, headersOnly, range, Source(http), ct);
                    if (content.Zip is { } zip)
                    {
                        http.Response.RegisterForDispose(zip);
                        var source = Source(http);
                        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
                        return new ZipStreamResult(zip, async token =>
                        {
                            // A scope of its own: every revalidation reads the current state, not what this request already loaded.
                            await using var scope = scopes.CreateAsyncScope();
                            return await scope.ServiceProvider.GetRequiredService<ContentTickets>().CanContinueZipAsync(zip.Ticket, source, token);
                        }, loggers.CreateLogger("DeviceCloud.Storage.Content"));
                    }
                    return new ContentStreamResult(content.Download, content.ContentType, content.Disposition);
                }
                catch (NodeException e) when (e.Code == NodeErrorCodes.ContentTicketInvalid)
                {
                    return new ContentTicketInvalidResult();
                }
                catch (RangeNotSatisfiableException e)
                {
                    return new RangeNotSatisfiableResult(e);
                }
                catch (BlobMissingException e)
                {
                    loggers.CreateLogger("DeviceCloud.Storage.Content").LogError(e.EngineError, "The Blob {Hash} of Version {VersionId} is missing from the engine.", e.Hash, e.VersionId);
                    throw;
                }
            })).WithContentSecurityHeaders();
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
