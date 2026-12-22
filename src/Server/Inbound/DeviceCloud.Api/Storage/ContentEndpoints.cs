using System.Globalization;
using System.Text;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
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
    /// <c>attachment; filename="&lt;ASCII&gt;"; filename*=UTF-8''&lt;encoded&gt;</c> (storage.md 12.4). The ASCII name replaces with <c>_</c> what is not ASCII,
    /// the quotes, <c>\</c>, <c>/</c>, <c>;</c> and the control characters, so a file name cannot inject headers; the star form carries the original name.
    /// </summary>
    public static string ContentDisposition(string fileName)
    {
        var ascii = new StringBuilder();
        foreach (var rune in fileName.EnumerateRunes())
            ascii.Append(rune.Value is < 0x20 or 0x7F or > 0x7E or '"' or '\\' or '/' or ';' ? '_' : (char)rune.Value);

        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(fileName))
        {
            if (b < 0x80 && IsAttrChar((char)b))
                encoded.Append((char)b);
            else
                encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }

    // attr-char of RFC 8187: ALPHA / DIGIT / "!" / "#" / "$" / "&" / "+" / "-" / "." / "^" / "_" / "`" / "|" / "~"
    private static bool IsAttrChar(char c) => char.IsAsciiLetterOrDigit(c) || "!#$&+-.^_`|~".Contains(c);
}

/// <summary>Writes the stream of a Blob straight to the response (never buffered) and disposes the download when it ends.</summary>
public sealed class ContentStreamResult(ContentDownload download) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        await using (download)
        {
            var response = http.Response;
            response.StatusCode = download.IsPartial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
            response.ContentType = "application/octet-stream";
            response.ContentLength = download.Length;
            response.Headers.ETag = $"\"{download.Hash}\"";
            response.Headers.AcceptRanges = "bytes";
            response.Headers.ContentDisposition = ContentHttp.ContentDisposition(download.FileName);
            response.Headers.XContentTypeOptions = "nosniff";
            if (download.IsPartial)
                response.Headers.ContentRange = $"bytes {download.Offset}-{download.Offset + download.Length - 1}/{download.TotalSize}";
            await download.Content.CopyToAsync(response.Body, http.RequestAborted);
        }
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

/// <summary>Answers <paramref name="inner"/> with one more header.</summary>
internal sealed class HeaderResult(IResult inner, string name, string value) : IResult
{
    public Task ExecuteAsync(HttpContext http)
    {
        http.Response.Headers[name] = value;
        return inner.ExecuteAsync(http);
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
                catch (NodeException e) when (e.Code == NodeErrorCodes.RangeNotSatisfiable && e.Extensions?["size"] is long size)
                {
                    return new HeaderResult(StorageProblemResults.From(e.Code, e.Extensions), "Content-Range", $"bytes */{size}");
                }
            })).RequireCurrentPrincipal().HideUnreadable();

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
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapGet("/api/nodes/{id:guid}/versions", (Guid id, ICurrentPrincipalAccessor accessor, NodeContent content, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok((await content.ListVersionsAsync(accessor.Current!, id, Source(http), ct)).Select(VersionResponse.From)))).RequireCurrentPrincipal().HideUnreadable();

        routes.MapPost("/api/nodes/{id:guid}/versions/{versionId:guid}/restore", (Guid id, Guid versionId, ICurrentPrincipalAccessor accessor, VersionManagement management, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var restored = await management.RestoreAsync(accessor.Current!, id, versionId, Source(http), ct);
                return Results.Created($"/api/nodes/{restored.NodeId}/versions", new RestoredVersionResponse(restored.VersionId));
            })).RequireCurrentPrincipal().HideUnreadable();

        routes.MapDelete("/api/nodes/{id:guid}/versions/{versionId:guid}", (Guid id, Guid versionId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] DeleteVersionRequest? request, bool? confirm, ICurrentPrincipalAccessor accessor, VersionManagement management, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await management.DeleteAsync(accessor.Current!, id, versionId, request?.Confirm ?? confirm ?? false, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal().HideUnreadable();

        return routes;
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
