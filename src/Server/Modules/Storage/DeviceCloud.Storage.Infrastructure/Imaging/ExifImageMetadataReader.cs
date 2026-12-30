using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Infrastructure.Imaging;

/// <summary>EXIF with <c>MetadataExtractor</c> (storage.md 14.2, Q108). Skeleton.</summary>
public sealed class ExifImageMetadataReader(ImageMetadataSettings settings) : IImageMetadataReader
{
    public int MaxHeaderBytes => settings.MaxHeaderBytes;

    public Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct) => Task.FromResult<ImageMetadata?>(null);
}
