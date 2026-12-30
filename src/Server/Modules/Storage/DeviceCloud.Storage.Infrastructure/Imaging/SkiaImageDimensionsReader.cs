using DeviceCloud.Storage.Application.Ports;
using SkiaSharp;

namespace DeviceCloud.Storage.Infrastructure.Imaging;

/// <summary>Reads the size from the header with <c>SKCodec</c>: no pixel buffer is allocated, however big the image says it is.</summary>
public sealed class SkiaImageDimensionsReader : IImageDimensionsReader
{
    public ImageDimensions? Read(Stream content)
    {
        using var managed = new SKManagedStream(content, disposeManagedStream: false);
        using var codec = SKCodec.Create(managed);
        return codec?.Info is { Width: > 0, Height: > 0 } info ? new ImageDimensions(info.Width, info.Height) : null;
    }
}
