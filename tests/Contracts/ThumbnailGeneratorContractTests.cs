using System.IO.Compression;
using System.Text;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Infrastructure.Imaging;
using ImageMagick;
using SkiaSharp;

namespace DeviceCloud.Contract.Tests;

/// <summary>
/// Contract suite of the <see cref="IThumbnailGenerator"/> port (ADR-0017, issue 0066). Images are built here, nothing is downloaded: a JPEG and a
/// PNG with Skia, a JPEG with EXIF orientation and a HEIC with Magick.NET, a PNG that only declares a huge size, and a truncated JPEG.
/// </summary>
public abstract class IThumbnailGeneratorContractTests
{
    protected abstract IThumbnailGenerator Create(bool heicEnabled = true);

    private static readonly ThumbnailSpec Spec = ThumbnailSpec.Default(100_000_000);

    protected static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.SteelBlue);
            using var paint = new SKPaint { Color = SKColors.OrangeRed };
            canvas.DrawRect(0, 0, width / 4f, height / 4f, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    protected static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Green);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] WebP(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Purple);
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }

    /// <summary>A PNG whose header says 30000 x 30000 with a valid CRC and a few bytes of data: it decodes nothing, it only declares its size.</summary>
    protected static byte[] PngBomb(int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteInt(ihdr, 0, width);
        WriteInt(ihdr, 4, height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        Chunk(output, "IHDR", ihdr);
        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(new byte[16]);
        Chunk(output, "IDAT", idat.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteInt(byte[] target, int at, int value)
    {
        target[at] = (byte)(value >> 24);
        target[at + 1] = (byte)(value >> 16);
        target[at + 2] = (byte)(value >> 8);
        target[at + 3] = (byte)value;
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        output.Write(length);
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        output.Write(body);
        var crc = new byte[4];
        WriteInt(crc, 0, unchecked((int)Crc32(body)));
        output.Write(crc);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>A JPEG with an EXIF APP1 segment that only says <c>Orientation = value</c> (big-endian TIFF, one IFD entry), inserted after SOI.</summary>
    private static byte[] JpegWithOrientation(int width, int height, ushort orientation)
    {
        var jpeg = Jpeg(width, height);
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0, 0, 0, 8,
            0x00, 0x01, 0x01, 0x12, 0x00, 0x03, 0, 0, 0, 1, (byte)(orientation >> 8), (byte)orientation, 0, 0,
            0, 0, 0, 0,
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    private static byte[]? TryHeic(int width, int height)
    {
        try
        {
            using var image = new MagickImage(MagickColors.OrangeRed, (uint)width, (uint)height);
            image.Format = MagickFormat.Heic;
            return image.ToByteArray();
        }
        catch (MagickException)
        {
            return null;
        }
    }

    private async Task<ThumbnailResult> RunAsync(byte[] bytes, bool heicEnabled = true, ThumbnailSpec? spec = null)
    {
        var generator = Create(heicEnabled);
        var format = generator.Probe(bytes.AsSpan(0, Math.Min(32, bytes.Length)));
        Assert.NotNull(format);
        using var stream = new MemoryStream(bytes);
        return await generator.GenerateAsync(stream, format.Value, spec ?? Spec, CancellationToken.None);
    }

    private static (int Width, int Height) Decode(byte[] webp)
    {
        Assert.Equal("RIFF", Encoding.ASCII.GetString(webp, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(webp, 8, 4));
        using var bitmap = SKBitmap.Decode(webp);
        Assert.NotNull(bitmap);
        return (bitmap.Width, bitmap.Height);
    }

    private static ThumbnailResult.Ok Ok(ThumbnailResult result) => Assert.IsType<ThumbnailResult.Ok>(result);

    // Escenario: una imagen JPEG genera las dos miniaturas
    [Fact]
    public async Task A_4000_by_3000_JPEG_gives_S_256_by_192_and_M_1024_by_768_as_WebP()
    {
        var ok = Ok(await RunAsync(Jpeg(4000, 3000)));

        var small = Assert.Single(ok.Thumbnails, t => t.Size == ThumbnailSize.S);
        var medium = Assert.Single(ok.Thumbnails, t => t.Size == ThumbnailSize.M);
        Assert.Equal((256, 192), (small.Width, small.Height));
        Assert.Equal((1024, 768), (medium.Width, medium.Height));
        Assert.Equal((256, 192), Decode(small.WebP));
        Assert.Equal((1024, 768), Decode(medium.WebP));
    }

    [Fact]
    public async Task A_small_image_is_never_enlarged()
    {
        var ok = Ok(await RunAsync(Png(100, 50)));

        Assert.All(ok.Thumbnails, t => Assert.Equal((100, 50), (t.Width, t.Height)));
    }

    [Fact]
    public async Task A_WebP_source_is_accepted()
    {
        var ok = Ok(await RunAsync(WebP(600, 400)));

        Assert.Equal((256, 171), (ok.Thumbnails.Single(t => t.Size == ThumbnailSize.S).Width, ok.Thumbnails.Single(t => t.Size == ThumbnailSize.S).Height));
        Assert.Equal((600, 400), (ok.Thumbnails.Single(t => t.Size == ThumbnailSize.M).Width, ok.Thumbnails.Single(t => t.Size == ThumbnailSize.M).Height));
    }

    [Fact]
    public async Task The_EXIF_orientation_is_applied_so_a_rotated_photo_comes_out_upright()
    {
        // 800 x 400 stored, "rotate 90 clockwise" in EXIF: it must look 400 x 800 (portrait).
        var jpeg = JpegWithOrientation(800, 400, 6);
        using (var probe = SKCodec.Create(new MemoryStream(jpeg)))
            Assert.Equal(SKEncodedOrigin.RightTop, probe.EncodedOrigin); // the test image really carries the tag
        var ok = Ok(await RunAsync(jpeg));

        var medium = ok.Thumbnails.Single(t => t.Size == ThumbnailSize.M);
        Assert.Equal((400, 800), (medium.Width, medium.Height));
        Assert.Equal((400, 800), Decode(medium.WebP));
    }

    // Escenario: un JPEG truncado falla
    [Fact]
    public async Task A_truncated_JPEG_fails_and_may_be_retried()
    {
        var whole = Jpeg(1600, 1200);

        var failed = Assert.IsType<ThumbnailResult.Failed>(await RunAsync(whole[..(whole.Length / 3)]));

        Assert.False(failed.Permanent);
        Assert.False(string.IsNullOrWhiteSpace(failed.Reason));
    }

    // Escenario: una imagen que supera MaxSourcePixels
    [Fact]
    public async Task An_image_above_the_pixel_limit_fails_permanently_without_decoding_it()
    {
        var bomb = PngBomb(30000, 30000);

        var failed = Assert.IsType<ThumbnailResult.Failed>(await RunAsync(bomb));

        Assert.True(failed.Permanent);
        Assert.Contains("pixel", failed.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_that_is_not_an_image_is_not_probed()
    {
        var generator = Create();

        Assert.Null(generator.Probe(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj")));
        Assert.Null(generator.Probe([]));
        Assert.Equal(ImageFormat.Jpeg, generator.Probe([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]));
        Assert.Equal(ImageFormat.Png, generator.Probe(PngBomb(10, 10)));
    }

    [Fact]
    public void HEIC_is_probed_only_while_it_is_enabled()
    {
        var heic = new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0, (byte)'m', (byte)'i', (byte)'f', (byte)'1' };

        Assert.Equal(ImageFormat.Heic, Create(heicEnabled: true).Probe(heic));
        Assert.Null(Create(heicEnabled: false).Probe(heic));
    }

    // Escenario: HEIC (iPhone); the real files are tried by the user, see docs/modules/storage.md
    [HeicEncoderFact]
    public async Task A_HEIC_image_gives_both_thumbnails()
    {
        var heic = TryHeic(1200, 800)!;

        var ok = Ok(await RunAsync(heic));

        Assert.Equal((1024, 683), (ok.Thumbnails.Single(t => t.Size == ThumbnailSize.M).Width, ok.Thumbnails.Single(t => t.Size == ThumbnailSize.M).Height));
        Assert.Equal(256, ok.Thumbnails.Single(t => t.Size == ThumbnailSize.S).Width);
    }
}

/// <summary>xunit 2 has no dynamic skip: skipped, with the reason, when the Magick.NET of this machine cannot write HEIC to make the test image.</summary>
public sealed class HeicEncoderFactAttribute : FactAttribute
{
    public HeicEncoderFactAttribute()
    {
        if (!CanEncode())
            Skip = "This Magick.NET build cannot write HEIC, so the test image cannot be made here; the real iPhone files are tried by the user (issue 0066).";
    }

    private static bool CanEncode()
    {
        try
        {
            // Same configuration as production: the policy only takes effect before the first use of Magick in the process.
            ImageThumbnailGenerator.ConfigureMagick(new ThumbnailSettings());
            using var image = new MagickImage(MagickColors.Red, 16, 16);
            image.Format = MagickFormat.Heic;
            return image.ToByteArray().Length > 0;
        }
        catch (MagickException)
        {
            return false;
        }
    }
}

public sealed class ImageThumbnailGeneratorContractTests : IThumbnailGeneratorContractTests
{
    private sealed class Fixed(StorageSettingsSnapshot snapshot) : IStorageSettings
    {
        public StorageSettingsSnapshot Current { get; } = snapshot;
    }

    protected override IThumbnailGenerator Create(bool heicEnabled = true) =>
        new ImageThumbnailGenerator(new Fixed(new StorageSettingsSnapshot { Thumbnails = new ThumbnailSettings { HeicEnabled = heicEnabled } }));

    // The HEIC path hands the file to ImageMagick, which has a long history of dangerous coders (SVG, MVG, PDF, URL...): only HEIC may be read.
    [Fact]
    public async Task Magick_reads_nothing_but_HEIC_and_its_limits_follow_the_pixel_setting()
    {
        var generator = Create();
        var png = Png(40, 30);
        var svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\"/></svg>");

        var pngAsHeic = await generator.GenerateAsync(new MemoryStream(png), ImageFormat.Heic, ThumbnailSpec.Default(100_000_000), default);
        var svgAsHeic = await generator.GenerateAsync(new MemoryStream(svg), ImageFormat.Heic, ThumbnailSpec.Default(100_000_000), default);

        Assert.IsType<ThumbnailResult.Failed>(pngAsHeic);
        Assert.IsType<ThumbnailResult.Failed>(svgAsHeic);
        // The policy is process-wide: any other use of Magick in this process is denied too, not only the one of the generator.
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(png));
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(svg));
        Assert.Equal(65_536u, ResourceLimits.Width);
        Assert.Equal(65_536u, ResourceLimits.Height);
        Assert.Equal(100_000_000UL * 8, ResourceLimits.Area);
        Assert.Equal(100_000_000UL * 16, ResourceLimits.Memory);
    }
}
