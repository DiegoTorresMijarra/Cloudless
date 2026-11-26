namespace DeviceCloud.Storage.Application;

/// <summary>Byte range of a Blob: <see cref="Length"/> bytes starting <see cref="Offset"/> bytes from the start.
/// A range that goes past the end of the Blob is clamped to it.</summary>
public readonly record struct ByteRange
{
    public long Offset { get; }

    public long Length { get; }

    public ByteRange(long offset, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        Offset = offset;
        Length = length;
    }
}
