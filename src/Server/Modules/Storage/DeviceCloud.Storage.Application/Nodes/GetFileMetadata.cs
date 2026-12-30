using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Limits of the reading of image metadata (<c>Storage:Metadata</c>).</summary>
public sealed record ImageMetadataSettings(int MaxHeaderBytes = 1024 * 1024);

/// <summary>Who uploaded the Version: the type of principal and the visible name of the user it belongs to.</summary>
public sealed record FileAuthorView(string Type, string? Name);

/// <summary>EXIF as it is shown: texts cleaned and <see cref="Location"/> only when it was asked for.</summary>
public sealed record ExifView(
    DateTime? TakenAt, string? CameraMake, string? CameraModel, int? Orientation, double? ExposureTime, double? FNumber, int? Iso, double? FocalLength,
    string? Software, ImageLocation? Location);

/// <summary><see cref="ExifStatus"/> is null for what is not an image; otherwise <c>ok</c>, <c>unavailable</c> or <c>unreadable</c>.</summary>
public sealed record FileMetadataView(
    Guid NodeId, string Kind, string Name, IReadOnlyList<PathItem> Path, Guid VersionId, long Size, string Sha256, DateTimeOffset SourceMTime,
    DateTimeOffset UploadedAt, FileAuthorView UploadedBy, string DetectedType, int? Width, int? Height, ExifView? Exif, string? ExifStatus);

/// <summary>The metadata of a Version of a File (mcp.md 6.2, storage.md 14.2). Same permissions as reading it.</summary>
public sealed class GetFileMetadata(
    NodeContent content,
    INodeRepository nodes,
    IAuthorizationQueries authorizationQueries,
    IIdentityQueries identity,
    IBlobStore blobs,
    IImageMetadataReader reader,
    IImageDimensionsReader dimensions,
    ImageMetadataSettings settings)
{
    public Task<FileMetadataView> GetAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, bool includeLocation, string? sourceAddress, CancellationToken ct)
    {
        _ = (content, nodes, authorizationQueries, identity, blobs, reader, dimensions, settings);
        return Task.FromResult(new FileMetadataView(Guid.Empty, "", "", [], Guid.Empty, 0, "", default, default, new FileAuthorView("", null), "", null, null, null, null));
    }
}
