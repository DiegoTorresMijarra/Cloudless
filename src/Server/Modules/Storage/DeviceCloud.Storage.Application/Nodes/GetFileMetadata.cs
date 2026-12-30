using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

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
    private static readonly string[] ImageTypes = ["image/jpeg", "image/png", "image/webp"];

    public async Task<FileMetadataView> GetAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, bool includeLocation, string? sourceAddress, CancellationToken ct)
    {
        var (node, version) = await content.AuthorizeVersionAsync(principal, nodeId, versionId, sourceAddress, ct);

        var detected = "application/octet-stream";
        ImageDimensions? size = null;
        ExifView? exif = null;
        string? status = null;
        if (version.Size > 0)
        {
            try
            {
                var header = await ReadStartAsync(version, ContentSniffer.HeaderLength, ct);
                detected = ContentSniffer.Detect(header) ?? detected;
                if (ImageTypes.Contains(detected))
                {
                    var start = await ReadStartAsync(version, settings.MaxHeaderBytes, ct);
                    size = dimensions.Read(new MemoryStream(start, writable: false));
                    (exif, status) = await ReadExifAsync(start, detected, includeLocation, ct);
                }
            }
            catch (BlobNotFoundException e)
            {
                throw await content.BlobMissingAsync(principal, nodeId, version, e, sourceAddress);
            }
        }

        var author = await identity.GetUserSummaryAsync(version.UploadedBy.OwnerUserId.Value, ct);
        return new FileMetadataView(
            nodeId, "file", node.Name.Value, await PathAsync(principal, node, ct), version.Id.Value, version.Size, version.BlobHash.Value,
            version.SourceMTime, version.UploadedAt,
            new FileAuthorView(version.UploadedBy.Type.ToString().ToLowerInvariant(), Clean(author?.DisplayName)),
            detected, size?.Width, size?.Height, exif, status);
    }

    private async Task<byte[]> ReadStartAsync(FileVersion version, int length, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(length, version.Size)];
        await using var stream = await blobs.OpenReadAsync(version.BlobHash, new ByteRange(0, buffer.Length), ct);
        await stream.ReadExactlyAsync(buffer, ct);
        return buffer;
    }

    private async Task<(ExifView? Exif, string Status)> ReadExifAsync(byte[] start, string detected, bool includeLocation, CancellationToken ct)
    {
        ImageMetadata? metadata;
        try
        {
            metadata = await reader.ReadAsync(new MemoryStream(start, writable: false), detected, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, "unreadable");
        }
        if (metadata is null)
            return (null, "unavailable");

        var view = new ExifView(metadata.TakenAt, Clean(metadata.CameraMake), Clean(metadata.CameraModel), metadata.Orientation, metadata.ExposureTime,
            metadata.FNumber, metadata.Iso, metadata.FocalLength, Clean(metadata.Software), includeLocation ? metadata.Location : null);
        // Nothing left to show is no exif: an image whose only datum is a location looks like one without metadata.
        return (view == new ExifView(null, null, null, null, null, null, null, null, null, null) ? null : view, "ok");
    }

    private static string? Clean(string? text) => text is null ? null : DisplayText.Clean(text) is { } clean && !string.IsNullOrWhiteSpace(clean) ? clean : null;

    /// <summary>The path from the top, with what the principal cannot read collapsed (storage.md 12.2).</summary>
    private async Task<IReadOnlyList<PathItem>> PathAsync(CurrentPrincipal principal, Node node, CancellationToken ct)
    {
        var chain = (await nodes.GetAncestorsAsync(node.Id, ct)).OrderByDescending(a => a.Depth).ToList();
        var ancestors = chain.Where(a => a.Depth > 0).Select(a => a.Node.Id.Value).ToList();
        var decisions = ancestors.Count == 0 ? null : await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, ancestors, ct);

        var path = new List<PathItem>(chain.Count);
        foreach (var (ancestor, depth) in chain)
        {
            var id = ancestor.Id.Value;
            // The Node itself was already authorised.
            PathItem.Append(path, depth == 0 || decisions![id] is AuthorizationDecision.Allowed, id, ancestor.Name.Value);
        }
        return path;
    }
}
