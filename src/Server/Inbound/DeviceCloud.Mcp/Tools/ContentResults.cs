using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeviceCloud.Mcp.Tools;

/// <summary>The text itself is not here: it goes in its own delimited block (mcp.md §7.2).</summary>
public sealed record ReadTextResult(
    Guid NodeId, Guid VersionId, string Encoding, long Size, long Offset, long EndOffset, bool HasMore,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? NextOffset);

public sealed record AuthorItem(string Type, [property: UntrustedText] string? Name);

public sealed record LocationItem(double Latitude, double Longitude,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Altitude);

/// <summary>What comes from inside the file; <see cref="TakenAt"/> has no time zone.</summary>
public sealed record ExifItem(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? TakenAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: UntrustedText] string? CameraMake,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: UntrustedText] string? CameraModel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Orientation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ExposureTime,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? FNumber,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Iso,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? FocalLength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [property: UntrustedText] string? Software,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocationItem? Location);

public sealed record MetadataResult(
    Guid Id, string Kind, [property: UntrustedText] string Name, [property: UntrustedText] string Path, Guid VersionId, long Size,
    string Sha256, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, AuthorItem UploadedBy, string DetectedType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Width,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExifItem? Exif,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExifStatus);

/// <summary>What the content tools do between the protocol and the use cases.</summary>
internal static class ContentCalls
{
    private const int MinReadLength = 4 * 1024;

    public static async Task<CallToolResult> ReadTextAsync(RequestContext<CallToolRequestParams> context, Guid nodeId, Guid? versionId,
        long offset, int? requestedLength, Guid? expectedVersionId, CancellationToken ct)
    {
        var services = context.Services!;
        var max = services.GetRequiredService<IOptions<McpOptions>>().Value.ReadText.MaxBytes;
        var length = requestedLength ?? max;
        if (offset < 0)
            return Invalid("offset", "No puede ser negativo.");
        if (length < MinReadLength || length > max)
            return Invalid("length", $"Debe estar entre {MinReadLength} y {max}.");

        context.Items[McpAuditFilter.OffsetItem] = offset;
        var caller = McpCaller.From(context.User)!;
        var limits = services.GetRequiredService<McpLimits>();
        var reservation = limits.ReserveReadBytes(caller, length, out var retryAfter);
        if (reservation is null)
        {
            context.Items[McpAuditFilter.RejectedByLimitItem] = true;
            await limits.RecordAsync(services, caller.Principal, McpLimitNames.ReadBytesPerHour, address: null);
            return ToolResults.Error(McpErrorCodes.RateLimited, McpLimits.Seconds(retryAfter));
        }

        long read = 0;
        try
        {
            return await RunAsync(context, nodeId, async principal =>
            {
                var view = await services.GetRequiredService<ReadTextContent>()
                    .ReadAsync(principal, nodeId, versionId, offset, length, expectedVersionId, Address(services), ct);
                read = view.EndOffset - view.Offset;
                context.Items[McpAuditFilter.OffsetItem] = view.Offset;
                context.Items[McpAuditFilter.BytesReadItem] = read;

                var result = ToolResults.Ok(new ReadTextResult(view.NodeId, view.VersionId, view.Encoding, view.Size, view.Offset,
                    view.EndOffset, view.HasMore, view.NextOffset));
                result.Content = [.. result.Content, new TextContentBlock { Text = UntrustedData.Wrap(view.Text) }];
                return result;
            }, ct);
        }
        finally
        {
            reservation.Settle(read);
        }
    }

    public static Task<CallToolResult> GetMetadataAsync(RequestContext<CallToolRequestParams> context, Guid nodeId, Guid? versionId,
        bool includeLocation, CancellationToken ct) =>
        RunAsync(context, nodeId, async principal =>
        {
            var services = context.Services!;
            var view = await services.GetRequiredService<GetFileMetadata>()
                .GetAsync(principal, nodeId, versionId, includeLocation, Address(services), ct);
            var exif = view.Exif is not { } e ? null : new ExifItem(e.TakenAt, e.CameraMake, e.CameraModel, e.Orientation, e.ExposureTime,
                e.FNumber, e.Iso, e.FocalLength, e.Software,
                e.Location is { } l ? new LocationItem(l.Latitude, l.Longitude, l.Altitude) : null);
            return ToolResults.Ok(new MetadataResult(view.NodeId, view.Kind, view.Name, TrimmedPath.Of(view.Path.Select(p => p.Name)),
                view.VersionId, view.Size, view.Sha256, view.SourceMTime, view.UploadedAt,
                new AuthorItem(view.UploadedBy.Type, view.UploadedBy.Name), view.DetectedType, view.Width, view.Height, exif, view.ExifStatus));
        }, ct);

    private static CallToolResult Invalid(string field, string reason) =>
        ToolResults.Error(McpErrorCodes.InvalidArguments, details: new Dictionary<string, string> { [field] = reason });

    private static string? Address(IServiceProvider services) =>
        services.GetService<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();

    /// <summary>A Node that cannot be read answers as one that does not exist; the extra fields of a refusal go in <c>details</c>.</summary>
    private static async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, Guid nodeId,
        Func<CurrentPrincipal, Task<CallToolResult>> query, CancellationToken ct)
    {
        var services = context.Services!;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
        try
        {
            return await query(principal);
        }
        catch (NodeException refused)
        {
            var error = await ToolResults.ErrorAsync(refused.Code, services.GetRequiredService<IAuthorizationService>(), principal, ct, nodeId);
            if (refused.Extensions is { } extensions)
            {
                var content = JsonObject.Create(error.StructuredContent!.Value)!;
                content["details"] = JsonSerializer.SerializeToNode(extensions, JsonSerializerOptions.Web);
                error.StructuredContent = JsonSerializer.SerializeToElement(content);
            }

            return error;
        }
    }
}
