using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using ImageMagick;
using SkiaSharp;

namespace DeviceCloud.Storage.Infrastructure.Imaging;

/// <summary>
/// Adapter of <see cref="IThumbnailGenerator"/> (issue 0066, spike S6): SkiaSharp (native assets without dependencies) decodes JPEG, PNG and WebP and
/// encodes every WebP; Magick.NET Q16 decodes HEIC only, and only while <c>Thumbnails.HeicEnabled</c> is on. The image is decoded once: M comes from the
/// decode (JPEG is decoded at a reduced scale) and S from M. The orientation is applied, nothing is ever enlarged, and a limit that is exceeded is a
/// permanent failure that is decided from the header, before any pixel is decoded.
/// </summary>
public sealed class ImageThumbnailGenerator(IStorageSettings settings) : IThumbnailGenerator
{
    private static readonly string[] HeicBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis"];

    /// <summary>
    /// Magick only reads HEIC: every other coder (SVG, MVG, PDF, URL, text... the usual doors of ImageMagick) is denied, and the paths and delegates with them.
    /// The policy is process-wide and can only be set once, before the first use of Magick.
    /// </summary>
    private const string MagickPolicy = """
        <policymap>
          <policy domain="delegate" rights="none" pattern="*" />
          <policy domain="filter" rights="none" pattern="*" />
          <policy domain="module" rights="none" pattern="*" />
          <policy domain="path" rights="none" pattern="@*" />
          <policy domain="coder" rights="none" pattern="*" />
          <policy domain="coder" rights="read|write" pattern="{HEIC,HEIF}" />
          <policy domain="coder" rights="write" pattern="{PNG}" />
        </policymap>
        """;

    private static readonly object MagickLock = new();
    private static bool _magickConfigured;

    /// <summary>
    /// The limits of Magick are process-wide too and are set once from the first settings: a pixel is 8 bytes in Q16 with alpha, so the area and the memory
    /// cover a source of <c>MaxSourcePixels</c> (plus the copy that AutoOrient and Resize make, hence the factor 2); beyond that Magick fails instead of
    /// taking the machine. A change of <c>Thumbnails:MaxSourcePixels</c> applies to Magick after a restart; the header check applies at once.
    /// </summary>
    public static void ConfigureMagick(ThumbnailSettings thumbnails)
    {
        lock (MagickLock)
        {
            if (_magickConfigured)
                return;
            var files = ImageMagick.Configuration.ConfigurationFiles.Default;
            files.Policy.Data = MagickPolicy;
            MagickNET.Initialize(files);
            var bytes = (ulong)Math.Min(thumbnails.MaxSourcePixels, long.MaxValue / 16) * 8;
            ResourceLimits.Width = 65_536;
            ResourceLimits.Height = 65_536;
            ResourceLimits.Area = bytes;
            ResourceLimits.Memory = bytes * 2;
            _magickConfigured = true;
        }
    }

    public ImageFormat? Probe(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return ImageFormat.Jpeg;
        if (header.Length >= 8 && header[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return ImageFormat.Png;
        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ImageFormat.WebP;
        if (settings.Current.Thumbnails.HeicEnabled && IsHeic(header))
            return ImageFormat.Heic;
        return null;
    }

    /// <summary>ISO base media: <c>size</c> + <c>ftyp</c> + major brand + minor version + compatible brands.</summary>
    private static bool IsHeic(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12 || !header.Slice(4, 4).SequenceEqual("ftyp"u8))
            return false;
        for (var at = 8; at + 4 <= header.Length; at += at == 8 ? 8 : 4) // the minor version (4 bytes) sits after the major brand
        {
            var brand = System.Text.Encoding.ASCII.GetString(header.Slice(at, 4));
            if (Array.IndexOf(HeicBrands, brand) >= 0)
                return true;
        }
        return false;
    }

    public Task<ThumbnailResult> GenerateAsync(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct) =>
        // The decoders are synchronous: they run on the pool so that the caller's thread (and its timeout) stay free.
        Task.Run(() => Generate(source, format, spec, ct), ct);

    private ThumbnailResult Generate(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct)
    {
        try
        {
            return format == ImageFormat.Heic ? GenerateFromHeic(source, spec, ct) : GenerateWithSkia(source, spec, ct, orient: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            // A decoder that throws on a bad file: not a reason to stop the worker. It can be retried (a transient error looks the same).
            return new ThumbnailResult.Failed($"decode_error: {e.GetType().Name}", Permanent: false);
        }
    }

    private static ThumbnailResult GenerateWithSkia(Stream source, ThumbnailSpec spec, CancellationToken ct, bool orient)
    {
        using var managed = new SKManagedStream(source, disposeManagedStream: false);
        using var codec = SKCodec.Create(managed);
        if (codec is null)
            return new ThumbnailResult.Failed("not_decodable", Permanent: false);

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0)
            return new ThumbnailResult.Failed("empty_image", Permanent: false);
        // Decided from the header: a decompression bomb is refused before it is decoded.
        if ((long)info.Width * info.Height > spec.MaxSourcePixels)
            return new ThumbnailResult.Failed($"exceeds MaxSourcePixels ({(long)info.Width * info.Height} pixels)", Permanent: true);
        ct.ThrowIfCancellationRequested();

        // JPEG decodes at 1/2, 1/4 or 1/8 of its size for free; the other formats answer their own size.
        var size = new SKSizeI(info.Width, info.Height);
        foreach (var candidate in new[] { 0.125f, 0.25f, 0.5f })
        {
            // The smallest supported scale that still has the medium side: a smaller decode would have to be enlarged.
            var scaled = codec.GetScaledDimensions(candidate);
            if (scaled.Width > 0 && scaled.Height > 0 && Math.Max(scaled.Width, scaled.Height) >= spec.MediumSide)
            {
                size = scaled;
                break;
            }
        }
        var decodeInfo = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        // IncompleteInput is a truncated file: the pixels that were not read are gray, and a gray thumbnail is worse than none.
        if (result != SKCodecResult.Success)
            return new ThumbnailResult.Failed($"decode_{result}", Permanent: false);
        ct.ThrowIfCancellationRequested();

        using var upright = orient ? Orient(decoded, codec.EncodedOrigin) : null;
        var image = upright ?? decoded;
        using var medium = Fit(image, spec.MediumSide);
        ct.ThrowIfCancellationRequested();
        using var small = Fit(medium ?? image, spec.SmallSide);

        var mediumBitmap = medium ?? image;
        var smallBitmap = small ?? mediumBitmap;
        return new ThumbnailResult.Ok(
        [
            Encode(ThumbnailSize.S, smallBitmap, spec.Quality),
            Encode(ThumbnailSize.M, mediumBitmap, spec.Quality),
        ]);
    }

    private ThumbnailResult GenerateFromHeic(Stream source, ThumbnailSpec spec, CancellationToken ct)
    {
        if (!settings.Current.Thumbnails.HeicEnabled)
            return new ThumbnailResult.Unsupported();

        ConfigureMagick(settings.Current.Thumbnails);
        var readSettings = new MagickReadSettings { Format = MagickFormat.Heic };
        var info = new MagickImageInfo();
        info.Read(source, readSettings);
        if ((long)info.Width * info.Height > spec.MaxSourcePixels)
            return new ThumbnailResult.Failed($"exceeds MaxSourcePixels ({(long)info.Width * info.Height} pixels)", Permanent: true);
        ct.ThrowIfCancellationRequested();

        source.Position = 0;
        using var image = new MagickImage();
        string? warning = null;
        // A truncated or damaged file can decode "successfully" with a warning and a gray area (spike S6): a warning is an error.
        image.Warning += (_, e) => warning ??= e.Message;
        image.Read(source, readSettings);
        if (warning is not null)
            return new ThumbnailResult.Failed($"decode_warning: {warning}", Permanent: false);
        ct.ThrowIfCancellationRequested();

        // Shrink to the medium side first (never enlarge): orienting a 12 Mpx image only to throw 11 of them away costs memory and time.
        // The orientation is applied afterwards on the small copy, and the common pipeline continues from an 8-bit PNG.
        image.Resize(new MagickGeometry((uint)spec.MediumSide, (uint)spec.MediumSide) { Less = false, Greater = true });
        image.AutoOrient();
        image.Strip();
        image.Depth = 8;
        using var intermediate = new MemoryStream(image.ToByteArray(MagickFormat.Png));
        return GenerateWithSkia(intermediate, spec, ct, orient: false);
    }

    /// <summary>The bitmap resized to fit <paramref name="side"/> on its longest side, or null if it already fits (never enlarges).</summary>
    private static SKBitmap? Fit(SKBitmap bitmap, int side)
    {
        var longest = Math.Max(bitmap.Width, bitmap.Height);
        if (longest <= side)
            return null;
        var factor = (double)side / longest;
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * factor)), Math.Max(1, (int)Math.Round(bitmap.Height * factor)), bitmap.ColorType, bitmap.AlphaType);
        return bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
               ?? throw new InvalidOperationException("The image could not be resized.");
    }

    private static GeneratedThumbnail Encode(ThumbnailSize size, SKBitmap bitmap, int quality)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, quality) ?? throw new InvalidOperationException("The WebP could not be encoded.");
        return new GeneratedThumbnail(size, bitmap.Width, bitmap.Height, data.ToArray());
    }

    /// <summary>Applies the EXIF orientation: returns null if the image is already upright.</summary>
    private static SKBitmap? Orient(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
            return null;
        float w = bitmap.Width, h = bitmap.Height;
        var swaps = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var result = new SKBitmap(new SKImageInfo(swaps ? bitmap.Height : bitmap.Width, swaps ? bitmap.Width : bitmap.Height, bitmap.ColorType, bitmap.AlphaType));
        using var canvas = new SKCanvas(result);
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
        return result;
    }
}
