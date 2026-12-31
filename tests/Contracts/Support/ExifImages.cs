using System.Buffers.Binary;
using System.Text;

namespace DeviceCloud.Contract.Tests.Support;

/// <summary>
/// Images with EXIF built byte by byte (issue 0279): no photo of anybody and no real location. The pixels are not valid: nothing here
/// decodes them. Also used by the unit tests, which link this file.
/// </summary>
public static class ExifImages
{
    public const ushort Ascii = 2, Short = 3, Long = 4, Rational = 5, Byte = 1;

    /// <summary>One entry of an IFD. <see cref="Count"/> and <see cref="RawValue"/> can lie about what is really there.</summary>
    public sealed record Entry(ushort Tag, ushort Type, uint Count, byte[] Value, uint? RawValue = null);

    public static Entry Text(ushort tag, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        return new(tag, Ascii, (uint)bytes.Length, bytes);
    }

    public static Entry U16(ushort tag, ushort value) => new(tag, Short, 1, [(byte)value, (byte)(value >> 8)]);

    public static Entry U32(ushort tag, uint value) => new(tag, Long, 1, BitConverter.GetBytes(value));

    public static Entry U8(ushort tag, byte value) => new(tag, Byte, 1, [value]);

    public static Entry Ratio(ushort tag, params (uint N, uint D)[] values) =>
        new(tag, Rational, (uint)values.Length, values.SelectMany(v => BitConverter.GetBytes(v.N).Concat(BitConverter.GetBytes(v.D))).ToArray());

    public static List<Entry> CameraIfd0() =>
    [
        Text(0x010F, "Acme"), Text(0x0110, "Model One"), U16(0x0112, 6), Text(0x0131, "Editor 2.0"),
    ];

    public static List<Entry> CameraSubIfd() =>
    [
        Ratio(0x829A, (1, 250)), Ratio(0x829D, (28, 10)), U16(0x8827, 200), Text(0x9003, "2026:07:14 10:30:05"),
        Text(0x9011, "+02:00"), Ratio(0x920A, (43, 10)),
    ];

    /// <summary>1° 30' 0" S, 2° 15' 36" W, 25 m below sea level: the middle of the ocean.</summary>
    public static List<Entry> Gps() =>
    [
        Text(0x0001, "S"), Ratio(0x0002, (1, 1), (30, 1), (0, 1)), Text(0x0003, "W"), Ratio(0x0004, (2, 1), (15, 1), (36, 1)),
        U8(0x0005, 1), Ratio(0x0006, (25, 1)),
    ];

    /// <summary>A little-endian TIFF block: IFD0, and the EXIF and GPS sub-IFDs it points to.</summary>
    public static byte[] Tiff(IEnumerable<Entry>? ifd0 = null, IEnumerable<Entry>? sub = null, IEnumerable<Entry>? gps = null)
    {
        var first = (ifd0 ?? []).ToList();
        var subEntries = sub?.ToList();
        var gpsEntries = gps?.ToList();
        var pointers = (subEntries is null ? 0 : 1) + (gpsEntries is null ? 0 : 1);
        var subStart = 8 + Size(first) + 12 * pointers;
        var gpsStart = subStart + (subEntries is null ? 0 : Size(subEntries));
        if (subEntries is not null)
            first.Add(U32(0x8769, (uint)subStart));
        if (gpsEntries is not null)
            first.Add(U32(0x8825, (uint)gpsStart));

        var output = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 };
        output.AddRange(Ifd(first, 8));
        if (subEntries is not null)
            output.AddRange(Ifd(subEntries, subStart));
        if (gpsEntries is not null)
            output.AddRange(Ifd(gpsEntries, gpsStart));
        return [.. output];
    }

    private static int Size(IReadOnlyCollection<Entry> entries) =>
        2 + 12 * entries.Count + 4 + entries.Sum(e => e.Value.Length > 4 ? e.Value.Length : 0);

    private static byte[] Ifd(IReadOnlyList<Entry> entries, int start)
    {
        var head = new List<byte>();
        var data = new List<byte>();
        var dataStart = start + 2 + 12 * entries.Count + 4;
        head.AddRange(BitConverter.GetBytes((ushort)entries.Count));
        foreach (var e in entries.OrderBy(e => e.Tag))
        {
            head.AddRange(BitConverter.GetBytes(e.Tag));
            head.AddRange(BitConverter.GetBytes(e.Type));
            head.AddRange(BitConverter.GetBytes(e.Count));
            if (e.RawValue is { } raw)
                head.AddRange(BitConverter.GetBytes(raw));
            else if (e.Value.Length <= 4)
                head.AddRange(e.Value.Concat(new byte[4 - e.Value.Length]));
            else
            {
                head.AddRange(BitConverter.GetBytes((uint)(dataStart + data.Count)));
                data.AddRange(e.Value);
            }
        }
        head.AddRange(new byte[4]);
        return [.. head, .. data];
    }

    public static byte[] Sample(bool gps = true) => Tiff(CameraIfd0(), CameraSubIfd(), gps ? Gps() : null);

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var length = payload.Length + 2;
        return [0xFF, marker, (byte)(length >> 8), (byte)length, .. payload];
    }

    /// <summary>A JPEG with the block in APP1; <paramref name="padding"/> bytes of APP2 follow it before the image data.</summary>
    public static byte[] Jpeg(byte[]? tiff, int padding = 0)
    {
        var output = new List<byte> { 0xFF, 0xD8 };
        if (tiff is not null)
            output.AddRange(Segment(0xE1, [.. "Exif\0\0"u8, .. tiff]));
        for (var left = padding; left > 0; left -= 65000)
            output.AddRange(Segment(0xE2, new byte[Math.Min(left, 65000)]));
        output.AddRange(Segment(0xDA, new byte[10]));
        output.AddRange(new byte[] { 0xFF, 0xD9 });
        return [.. output];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        return chunk; // The CRC is left at zero: the reader of metadata does not check it.
    }

    public static byte[] Png(byte[]? tiff) =>
    [
        0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, .. Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]),
        .. tiff is null ? [] : Chunk("eXIf", tiff), .. Chunk("IEND", []),
    ];

    public static byte[] WebP(byte[]? tiff)
    {
        var body = new List<byte>("WEBP"u8.ToArray());
        void Add(string type, byte[] data)
        {
            body.AddRange(Encoding.ASCII.GetBytes(type));
            body.AddRange(BitConverter.GetBytes(data.Length));
            body.AddRange(data);
            if (data.Length % 2 == 1)
                body.Add(0);
        }
        Add("VP8 ", new byte[11]);
        if (tiff is not null)
            Add("EXIF", tiff);
        return [.. "RIFF"u8, .. BitConverter.GetBytes(body.Count), .. body];
    }
}
