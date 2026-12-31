using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.IO;
using Directory = MetadataExtractor.Directory;

namespace DeviceCloud.Storage.Infrastructure.Imaging;

/// <summary>
/// EXIF with <c>MetadataExtractor</c> (storage.md 14.2, Q108). The content is hostile: only the EXIF block of the container is parsed (the
/// rest of the library's readers would inflate compressed PNG chunks and parse XMP), and the parser works over a reader with a budget of
/// reads and bytes, which bounds its time, its memory and its recursion.
/// </summary>
public sealed class ExifImageMetadataReader(ImageMetadataSettings settings) : IImageMetadataReader
{
    private const int MaxBlockBytes = 128 * 1024;
    private const int MaxReads = 20_000;
    private const long MaxBytesRead = 4 * 1024 * 1024;
    private const int MaxTextLength = 1024;

    public async Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var head = await ReadHeadAsync(content, settings.MaxHeaderBytes, ct);
        if (FindBlock(head) is not { } block)
            return new ImageMetadata();
        try
        {
            return Parse(block);
        }
        catch (Exception e) when (e is not UnreadableImageMetadataException)
        {
            throw new UnreadableImageMetadataException("The EXIF block cannot be read.", e);
        }
    }

    private static async Task<byte[]> ReadHeadAsync(Stream content, int limit, CancellationToken ct)
    {
        using var head = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (head.Length < limit)
        {
            var read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - head.Length)), ct);
            if (read == 0)
                break;
            head.Write(buffer, 0, read);
        }
        return head.ToArray();
    }

    /// <summary>The TIFF block with the EXIF, as much of it as there is; null when the image carries none.</summary>
    private static byte[]? FindBlock(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
            return FindInJpeg(head);
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]))
            return FindInPng(head);
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
            return FindInWebP(head);
        return null;
    }

    private static byte[]? FindInJpeg(ReadOnlySpan<byte> head)
    {
        var at = 2;
        while (at + 4 <= head.Length && head[at] == 0xFF)
        {
            var marker = head[at + 1];
            if (marker == 0xFF) // fill byte
                at++;
            else if (marker is 0x01 or (>= 0xD0 and <= 0xD8))
                at += 2;
            else if (marker is 0xD9 or 0xDA) // end of image, start of the image data
                break;
            else
            {
                var length = BinaryPrimitives.ReadUInt16BigEndian(head[(at + 2)..]);
                if (length < 2)
                    break;
                var payload = Slice(head, at + 4, length - 2);
                if (marker == 0xE1 && payload.StartsWith("Exif\0\0"u8))
                    return Block(payload[6..]);
                at += 2 + length;
            }
        }
        return null;
    }

    private static byte[]? FindInPng(ReadOnlySpan<byte> head)
    {
        long at = 8;
        while (at + 8 <= head.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(head[(int)at..]);
            var type = head.Slice((int)at + 4, 4);
            if (type.SequenceEqual("eXIf"u8))
                return Block(Slice(head, at + 8, length));
            if (type.SequenceEqual("IEND"u8))
                break;
            at += 12 + length;
        }
        return null;
    }

    private static byte[]? FindInWebP(ReadOnlySpan<byte> head)
    {
        long at = 12;
        while (at + 8 <= head.Length)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(head[((int)at + 4)..]);
            if (head.Slice((int)at, 4).SequenceEqual("EXIF"u8))
            {
                var payload = Slice(head, at + 8, length);
                return Block(payload.StartsWith("Exif\0\0"u8) ? payload[6..] : payload);
            }
            at += 8 + length + (length & 1);
        }
        return null;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> head, long start, long length) =>
        start >= head.Length ? default : head.Slice((int)start, (int)Math.Min(length, head.Length - start));

    private static byte[] Block(ReadOnlySpan<byte> payload) => payload[..Math.Min(payload.Length, MaxBlockBytes)].ToArray();

    private static ImageMetadata Parse(byte[] block)
    {
        var directories = new ExifReader().Extract(new BudgetedReader(block, new Budget(), 0, true), 0);
        var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        var sub = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
        var metadata = new ImageMetadata(
            TakenAt: Date(Text(sub, ExifDirectoryBase.TagDateTimeOriginal)),
            CameraMake: Text(ifd0, ExifDirectoryBase.TagMake),
            CameraModel: Text(ifd0, ExifDirectoryBase.TagModel),
            Orientation: Number(ifd0, ExifDirectoryBase.TagOrientation, 1, 8),
            ExposureTime: Ratio(sub, ExifDirectoryBase.TagExposureTime, 86_400),
            FNumber: Ratio(sub, ExifDirectoryBase.TagFNumber, 1000),
            Iso: Number(sub, ExifDirectoryBase.TagIsoEquivalent, 1, 10_000_000),
            FocalLength: Ratio(sub, ExifDirectoryBase.TagFocalLength, 100_000),
            Software: Text(ifd0, ExifDirectoryBase.TagSoftware),
            Location: Location(directories.OfType<GpsDirectory>().FirstOrDefault()));
        // With errors, whatever was read well is given; with errors and nothing, the block is unreadable.
        if (metadata == new ImageMetadata() && (directories.Count == 0 || directories.Any(d => d.HasError)))
            throw new UnreadableImageMetadataException("The EXIF block cannot be read.");
        return metadata;
    }

    private static string? Text(Directory? directory, int tag)
    {
        if (directory?.GetObject(tag) is not StringValue value)
            return null;
        var text = Encoding.UTF8.GetString(value.Bytes, 0, Math.Min(value.Bytes.Length, 4 * MaxTextLength));
        var end = text.IndexOf('\0');
        text = (end < 0 ? text : text[..end]).Trim();
        if (text.Length > MaxTextLength)
            text = text[..(char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength)];
        return text.Length == 0 ? null : text;
    }

    /// <summary>EXIF dates have no time zone, so none is made up (the kind stays unspecified).</summary>
    private static DateTime? Date(string? text) =>
        DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static int? Number(Directory? directory, int tag, int min, int max) =>
        directory is not null && directory.TryGetInt32(tag, out var value) && value >= min && value <= max ? value : null;

    private static double? Ratio(Directory? directory, int tag, double max) =>
        directory?.GetObject(tag) is Rational { Denominator: not 0 } value && value.ToDouble() is var d && double.IsFinite(d) && d > 0 && d <= max
            ? d
            : null;

    private static ImageLocation? Location(GpsDirectory? gps)
    {
        if (gps is null || !IsDefined(gps, GpsDirectory.TagLatitude) || !IsDefined(gps, GpsDirectory.TagLongitude) ||
            !gps.TryGetGeoLocation(out var point) ||
            !(Math.Abs(point.Latitude) <= 90 && Math.Abs(point.Longitude) <= 180)) // false for NaN too
            return null;

        double? altitude = null;
        if (gps.GetObject(GpsDirectory.TagAltitude) is Rational { Denominator: not 0 } value && Math.Abs(value.ToDouble()) <= 100_000)
            altitude = gps.TryGetInt32(GpsDirectory.TagAltitudeRef, out var below) && below == 1 ? -Math.Abs(value.ToDouble()) : value.ToDouble();
        return new ImageLocation(point.Latitude, point.Longitude, altitude);
    }

    private static bool IsDefined(GpsDirectory gps, int tag) =>
        gps.GetObject(tag) is Rational[] { Length: 3 } parts && parts.All(p => p.Denominator != 0);

    private sealed class Budget
    {
        private int _reads;
        private long _bytes;

        public void Charge(int bytes)
        {
            if (++_reads > MaxReads || (_bytes += bytes) > MaxBytesRead)
                throw new IOException("The EXIF block asks for too much work.");
        }
    }

    private sealed class BudgetedReader(byte[] data, Budget budget, int baseOffset, bool isMotorolaByteOrder)
        : IndexedReader(isMotorolaByteOrder)
    {
        public override long Length => data.Length - baseOffset;

        public override IndexedReader WithByteOrder(bool motorola) =>
            motorola == IsMotorolaByteOrder ? this : new BudgetedReader(data, budget, baseOffset, motorola);

        public override IndexedReader WithShiftedBaseOffset(int shift) =>
            new BudgetedReader(data, budget, checked(baseOffset + shift), IsMotorolaByteOrder);

        public override int ToUnshiftedOffset(int localOffset) => localOffset + baseOffset;

        protected override void ValidateIndex(int index, int bytesRequested)
        {
            if (index < 0 || bytesRequested < 0 || (long)baseOffset + index < 0 || (long)baseOffset + index + bytesRequested > data.Length)
                throw new IOException("Read outside the EXIF block.");
            budget.Charge(bytesRequested);
        }

        public override void GetBytes(int index, Span<byte> bytes)
        {
            ValidateIndex(index, bytes.Length);
            data.AsSpan(baseOffset + index, bytes.Length).CopyTo(bytes);
        }
    }
}
