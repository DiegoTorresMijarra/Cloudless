using System.Diagnostics;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Infrastructure.Imaging;
using static DeviceCloud.Contract.Tests.Support.ExifImages;

namespace DeviceCloud.Contract.Tests;

/// <summary>
/// Contract suite of the <see cref="IImageMetadataReader"/> port (ADR-0017, issues 0278 and 0279): whatever the bytes, the answer is null, a
/// metadata with values that make sense or <see cref="UnreadableImageMetadataException"/>, never any other failure.
/// </summary>
public abstract class IImageMetadataReaderContractTests
{
    protected abstract IImageMetadataReader Create(int maxHeaderBytes = 1024 * 1024);

    protected async Task<ImageMetadata?> ReadAsync(byte[] content, string type = "image/jpeg") =>
        await Create().ReadAsync(new MemoryStream(content, writable: false), type, default);

    protected async Task AssertSafeAsync(byte[] content, string type, string what)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var m = await ReadAsync(content, type);
            if (m is not null)
                AssertSane(m, what);
        }
        catch (UnreadableImageMetadataException)
        {
        }
        catch (Exception e)
        {
            Assert.Fail($"{what}: {e.GetType().Name}: {e.Message}");
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{what}: {watch.Elapsed}");
    }

    private static void AssertSane(ImageMetadata m, string what)
    {
        static bool In(double? v, double min, double max) => v is null || (double.IsFinite(v.Value) && v >= min && v <= max);
        Assert.True(m.Orientation is null or (>= 1 and <= 8), what);
        Assert.True(m.Iso is null or > 0, what);
        Assert.True(In(m.ExposureTime, double.Epsilon, 86_400), what);
        Assert.True(In(m.FNumber, double.Epsilon, 1000), what);
        Assert.True(In(m.FocalLength, double.Epsilon, 100_000), what);
        Assert.True(m.Location is null || (In(m.Location.Latitude, -90, 90) && In(m.Location.Longitude, -180, 180) && In(m.Location.Altitude, -100_000, 100_000)), what);
        foreach (var text in new[] { m.CameraMake, m.CameraModel, m.Software })
            Assert.True(text is null || text.Length <= 1024, what);
    }

    public static TheoryData<string> Formats => new() { "image/jpeg", "image/png", "image/webp" };

    protected static byte[] Container(string type, byte[]? tiff) => type switch
    {
        "image/png" => Png(tiff),
        "image/webp" => WebP(tiff),
        _ => Jpeg(tiff),
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task An_image_cut_at_any_point_never_fails_any_other_way(string type)
    {
        var image = Container(type, Sample());
        for (var length = 0; length < image.Length; length++)
            await AssertSafeAsync(image[..length], type, $"cut at {length}");
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Damaged_bytes_never_fail_any_other_way(string type)
    {
        var image = Container(type, Sample());
        var random = new Random(279);
        for (var round = 0; round < 3000; round++)
        {
            var copy = (byte[])image.Clone();
            for (var i = random.Next(1, 6); i > 0; i--)
                copy[random.Next(copy.Length)] = (byte)random.Next(2) switch { 0 => 0xFF, _ => (byte)random.Next(256) };
            await AssertSafeAsync(copy, type, $"round {round}");
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Declared_sizes_that_lie_never_fail_any_other_way(string type)
    {
        foreach (var count in new uint[] { 100_000, 0x7FFFFFFF, 0xFFFFFFFF })
            foreach (ushort valueType in new ushort[] { Ascii, Short, Long, Rational, 12 })
            {
                var entry = new Entry(0x0131, valueType, count, new byte[8], RawValue: 8);
                await AssertSafeAsync(Container(type, Tiff([entry], [entry], [entry])), type, $"count {count} type {valueType}");
            }
        await AssertSafeAsync(Container(type, Tiff([new Entry(0x0131, Ascii, 40, [], RawValue: 0xFFFFFF00)])), type, "offset out of range");
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Directories_that_point_to_each_other_end(string type)
    {
        // Both sub-IFD pointers back to IFD0, and an IFD0 whose next directory is itself.
        var looped = Tiff([U32(0x8769, 8), U32(0x8825, 8), Text(0x010F, "Acme")]);
        await AssertSafeAsync(Container(type, looped), type, "pointers to IFD0");
        var next = Tiff([Text(0x010F, "Acme")]);
        next[8 + 2 + 12] = 8;
        await AssertSafeAsync(Container(type, next), type, "next is itself");
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    public async Task A_very_deep_chain_of_directories_ends(string type)
    {
        const int levels = 40_000, size = 2 + 12 + 4;
        var tiff = new byte[8 + levels * size];
        Tiff().AsSpan(0, 8).CopyTo(tiff);
        for (var i = 0; i < levels; i++)
        {
            var at = 8 + i * size;
            tiff[at] = 1;
            BitConverter.GetBytes((ushort)0x8769).CopyTo(tiff, at + 2);
            BitConverter.GetBytes(Long).CopyTo(tiff, at + 4);
            BitConverter.GetBytes(1u).CopyTo(tiff, at + 6);
            BitConverter.GetBytes((uint)(at + size)).CopyTo(tiff, at + 10);
        }
        await AssertSafeAsync(Container(type, tiff), type, "deep chain");
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Many_entries_over_the_same_big_value_do_not_multiply_the_memory(string type)
    {
        var entries = Enumerable.Range(0x1000, 3000).Select(tag => new Entry((ushort)tag, Ascii, 30_000, [], RawValue: 8)).ToList();
        var tiff = Tiff(entries);
        var before = GC.GetAllocatedBytesForCurrentThread();
        await AssertSafeAsync(Container(type, tiff), type, "shared value");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32L * 1024 * 1024);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Impossible_values_are_dropped(string type)
    {
        var tiff = Tiff(
            [U16(0x0112, 99), Text(0x0131, new string('x', 30_000))],
            [Ratio(0x829A, (1, 0)), Ratio(0x829D, (0, 0)), U16(0x8827, 0), Text(0x9003, "2026:13:45 99:99:99"), Ratio(0x920A, (uint.MaxValue, 1))],
            [Text(0x0001, "N"), Ratio(0x0002, (200, 1), (0, 1), (0, 1)), Text(0x0003, "E"), Ratio(0x0004, (1, 0), (0, 1), (0, 1))]);
        await AssertSafeAsync(Container(type, tiff), type, "impossible");
    }

    [Fact]
    public async Task Content_that_is_not_an_image_never_fails_any_other_way()
    {
        foreach (var type in new[] { "image/jpeg", "image/png", "image/webp", "application/pdf" })
        {
            await AssertSafeAsync([], type, "empty");
            await AssertSafeAsync([.. Enumerable.Repeat((byte)0xFF, 100_000)], type, "all ones");
            await AssertSafeAsync(new byte[100_000], type, "all zeros");
        }
    }
}

public sealed class NullImageMetadataReaderContractTests : IImageMetadataReaderContractTests
{
    protected override IImageMetadataReader Create(int maxHeaderBytes = 1024 * 1024) => new NullImageMetadataReader();

    [Fact]
    public async Task It_never_reads_anything() => Assert.Null(await ReadAsync(Jpeg(Sample())));
}

public sealed class ExifImageMetadataReaderContractTests : IImageMetadataReaderContractTests
{
    protected override IImageMetadataReader Create(int maxHeaderBytes = 1024 * 1024) =>
        new ExifImageMetadataReader(new ImageMetadataSettings(maxHeaderBytes));

    private sealed class Counting(byte[] content) : MemoryStream(content, writable: false)
    {
        public long Total { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => Add(base.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Add(base.Read(buffer));
        public override int ReadByte() { var b = base.ReadByte(); if (b >= 0) Total++; return b; }
        private int Add(int n) { Total += n; return n; }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task It_reads_the_camera_the_date_and_the_location(string type)
    {
        var m = await ReadAsync(Container(type, Sample()), type);

        Assert.NotNull(m);
        Assert.Equal(new DateTime(2026, 7, 14, 10, 30, 5), m.TakenAt);
        Assert.Equal(DateTimeKind.Unspecified, m.TakenAt!.Value.Kind);
        Assert.Equal(("Acme", "Model One", "Editor 2.0"), (m.CameraMake, m.CameraModel, m.Software));
        Assert.Equal((6, 200), (m.Orientation, m.Iso));
        Assert.Equal(0.004, m.ExposureTime!.Value, 6);
        Assert.Equal(2.8, m.FNumber!.Value, 6);
        Assert.Equal(4.3, m.FocalLength!.Value, 6);
        Assert.Equal(-1.5, m.Location!.Latitude, 6);
        Assert.Equal(-2.26, m.Location.Longitude, 6);
        Assert.Equal(-25, m.Location.Altitude!.Value, 6);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task An_image_without_EXIF_has_nothing(string type) =>
        Assert.Equal(new ImageMetadata(), await ReadAsync(Container(type, null), type));

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Impossible_values_leave_the_field_empty_and_keep_the_rest(string type)
    {
        var tiff = Tiff(
            [U16(0x0112, 99), Text(0x010F, "Acme")],
            [Ratio(0x829A, (1, 0)), Ratio(0x829D, (0, 0)), U16(0x8827, 0), Text(0x9003, "0000:00:00 00:00:00")],
            [Text(0x0001, "N"), Ratio(0x0002, (200, 1), (0, 1), (0, 1)), Text(0x0003, "E"), Ratio(0x0004, (1, 1), (0, 1), (0, 1))]);

        Assert.Equal(new ImageMetadata(CameraMake: "Acme"), await ReadAsync(Container(type, tiff), type));
    }

    [Fact]
    public async Task Half_a_location_is_no_location()
    {
        var m = await ReadAsync(Jpeg(Tiff([Text(0x010F, "Acme")], gps: Gps().Where(e => e.Tag is 0x0001 or 0x0002))));

        Assert.NotNull(m);
        Assert.Null(m.Location);
        Assert.Equal("Acme", m.CameraMake);
    }

    [Fact]
    public async Task A_location_without_altitude_is_still_a_location()
    {
        var m = await ReadAsync(Jpeg(Tiff(gps: Gps().Where(e => e.Tag <= 0x0004))));

        Assert.NotNull(m?.Location);
        Assert.Null(m!.Location!.Altitude);
    }

    [Fact]
    public async Task A_huge_text_is_cut()
    {
        var m = await ReadAsync(Png(Tiff([Text(0x0131, new string('x', 100_000))])), "image/png");

        Assert.Equal(1024, m?.Software?.Length);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task A_broken_block_is_unreadable(string type) =>
        await Assert.ThrowsAsync<UnreadableImageMetadataException>(() => ReadAsync(Container(type, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]), type));

    /// <summary>Scenario "cabecera enorme" of the issue: 5 MiB of metadata before the image data.</summary>
    [Fact]
    public async Task A_huge_header_is_read_only_up_to_the_limit_and_what_was_read_is_given()
    {
        var content = new Counting(Jpeg(Sample(), padding: 5 * 1024 * 1024));

        var m = await Create(64 * 1024).ReadAsync(content, "image/jpeg", default);

        Assert.Equal("Model One", m?.CameraModel);
        Assert.InRange(content.Total, 1, 64 * 1024);
    }

    [Fact]
    public async Task A_cancelled_token_cancels()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().ReadAsync(new MemoryStream(Jpeg(Sample())), "image/jpeg", cancelled.Token));
    }
}
