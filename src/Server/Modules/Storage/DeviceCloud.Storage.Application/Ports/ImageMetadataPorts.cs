namespace DeviceCloud.Storage.Application.Ports;

public sealed record ImageLocation(double Latitude, double Longitude, double? Altitude);

/// <summary>What the metadata of an image says (storage.md 14.2). Every text comes from the file: it is untrusted.</summary>
public sealed record ImageMetadata(
    int? Width = null, int? Height = null, DateTime? TakenAt = null, string? CameraMake = null, string? CameraModel = null, int? Orientation = null,
    double? ExposureTime = null, double? FNumber = null, int? Iso = null, double? FocalLength = null, string? Software = null, ImageLocation? Location = null);

/// <summary>EXIF of an image (storage.md 14.2, Q108).</summary>
public interface IImageMetadataReader
{
    /// <summary>
    /// <paramref name="content"/> is the start of the file (at most <c>Storage:Metadata:MaxHeaderBytes</c>). Null when there is no reader;
    /// <see cref="UnreadableImageMetadataException"/> (or any other failure) when the content cannot be read.
    /// </summary>
    Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct);
}

/// <summary>No EXIF reader: the answer says <c>exifStatus = "unavailable"</c>.</summary>
public sealed class NullImageMetadataReader : IImageMetadataReader
{
    public Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct) => Task.FromResult<ImageMetadata?>(null);
}

/// <summary>The metadata of an image is broken or of a format the reader does not know.</summary>
public sealed class UnreadableImageMetadataException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record ImageDimensions(int Width, int Height);

/// <summary>The size of an image as its header declares it; the pixels are never decoded.</summary>
public interface IImageDimensionsReader
{
    /// <summary>Null when the header cannot be read. The size is the stored one: the EXIF orientation is not applied.</summary>
    ImageDimensions? Read(Stream content);
}
