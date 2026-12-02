using System.Diagnostics;
using ImageMagick;
using SkiaSharp;

// Spike S6 (issue 0065). One process = one (library, file) pair, so the peak RSS (VmHWM) belongs to that pair.
//   s6-heic-harness --lib skia|magick --file <path> --out <dir> [--repeat 5] [--threads 1] [--max-pixels 100000000]
// Prints one TSV line (see Header). The prototype pipeline is the one storage.md 6.10 describes: probe the header,
// decode once, orient (EXIF), generate M (1024) and S (256) as WebP without metadata, never upscale.

var opts = Options.Parse(args);
if (opts.PrintHeader)
{
    Console.WriteLine(Result.Header);
    return 0;
}

IThumbnailGenerator generator = opts.Lib switch
{
    "skia" => new SkiaGenerator(),
    "magick" => new MagickGenerator(opts.Threads),
    _ => throw new ArgumentException("--lib skia|magick"),
};

Directory.CreateDirectory(opts.OutDir);
var name = Path.GetFileNameWithoutExtension(opts.File) + "." + Path.GetExtension(opts.File).TrimStart('.');
var times = new List<double>();
ThumbnailOutcome outcome = new("Error", 0, 0, null, null, "");
for (var i = 0; i < opts.Repeat; i++)
{
    var sw = Stopwatch.StartNew();
    try
    {
        outcome = generator.Generate(opts.File, opts.MaxPixels);
    }
    catch (Exception e)
    {
        outcome = new("Failed", 0, 0, null, null, e.GetType().Name + ": " + e.Message.Replace('\t', ' ').Replace('\n', ' '));
    }

    sw.Stop();
    times.Add(sw.Elapsed.TotalMilliseconds);
    if (outcome.Status != "Ready") break; // errors are deterministic: one run is enough
}

string markerM = "";
if (outcome.Status == "Ready")
{
    File.WriteAllBytes(Path.Combine(opts.OutDir, $"{opts.Lib}-{name}.M.webp"), outcome.M!);
    File.WriteAllBytes(Path.Combine(opts.OutDir, $"{opts.Lib}-{name}.S.webp"), outcome.S!);
    markerM = RedMarkerCorner(outcome.M!);
}

times.Sort();
var warm = times.Count > 1 ? times.Skip(1).OrderBy(t => t).ToList() : times;
var median = warm[warm.Count / 2];
Console.WriteLine(new Result(opts.Lib, Path.GetFileName(opts.File), outcome.Status, outcome.Width, outcome.Height, times.First(),
    median, PeakRssMiB(), outcome.M?.Length ?? 0, outcome.S?.Length ?? 0, markerM, outcome.Note).ToString());
return 0;

static double PeakRssMiB()
{
    foreach (var line in File.ReadLines("/proc/self/status"))
        if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
            return double.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024.0;
    return 0;
}

// Which corner of the M thumbnail is red (the samples have a red square at the stored top-left): checks EXIF orientation.
static string RedMarkerCorner(byte[] webp)
{
    using var bmp = SKBitmap.Decode(webp);
    var dx = bmp.Width / 25;
    var dy = bmp.Height / 25;
    bool Red(int x, int y) => bmp.GetPixel(x, y) is { Red: > 200, Green: < 70, Blue: < 70 };
    var found = new List<string>();
    if (Red(dx, dy)) found.Add("TL");
    if (Red(bmp.Width - 1 - dx, dy)) found.Add("TR");
    if (Red(bmp.Width - 1 - dx, bmp.Height - 1 - dy)) found.Add("BR");
    if (Red(dx, bmp.Height - 1 - dy)) found.Add("BL");
    return found.Count == 0 ? "none" : string.Join('+', found);
}

internal sealed record Options(string Lib, string File, string OutDir, int Repeat, int Threads, long MaxPixels, bool PrintHeader)
{
    public static Options Parse(string[] args)
    {
        string Get(string key, string fallback)
        {
            var i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        return new(Get("--lib", ""), Get("--file", ""), Get("--out", "out"), int.Parse(Get("--repeat", "5")),
            int.Parse(Get("--threads", "1")), long.Parse(Get("--max-pixels", "100000000")), args.Contains("--header"));
    }
}

internal sealed record Result(string Lib, string File, string Status, int Width, int Height, double FirstMs, double MedianMs,
    double PeakRssMiB, int MBytes, int SBytes, string Marker, string Note)
{
    public const string Header = "lib\tfile\tstatus\twidth\theight\tfirst_ms\tmedian_ms\tpeak_rss_mib\tM_bytes\tS_bytes\tred_marker\tnote";

    public override string ToString() =>
        string.Join('\t', Lib, File, Status, Width, Height, FirstMs.ToString("F0"), MedianMs.ToString("F0"), PeakRssMiB.ToString("F0"),
            MBytes, SBytes, Marker, Note);
}

/// <summary>Result of a generation: <c>Ready</c>, <c>Unsupported</c> (not an image this library knows), <c>TooLarge</c> or <c>Failed</c>.</summary>
internal sealed record ThumbnailOutcome(string Status, int Width, int Height, byte[]? S, byte[]? M, string Note);

/// <summary>Prototype of the port that 0066 will define (kept here: the spike adds nothing to the repository's code).</summary>
internal interface IThumbnailGenerator
{
    ThumbnailOutcome Generate(string path, long maxPixels);
}

internal static class Sizes
{
    public const int M = 1024;
    public const int S = 256;
    public const int WebpQuality = 80;
}

internal sealed class SkiaGenerator : IThumbnailGenerator
{
    public ThumbnailOutcome Generate(string path, long maxPixels)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return new("Unsupported", 0, 0, null, null, "no codec");

        var info = codec.Info;
        if ((long)info.Width * info.Height > maxPixels)
            return new("TooLarge", info.Width, info.Height, null, null, $"{(long)info.Width * info.Height / 1_000_000} MP");

        var origin = codec.EncodedOrigin;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var orientedW = swap ? info.Height : info.Width;
        var orientedH = swap ? info.Width : info.Height;

        // Decode once, as small as the codec allows while staying >= M (JPEG decodes at 1/2, 1/4, 1/8 for free).
        var desired = Math.Min(1f, (float)Sizes.M / Math.Max(info.Width, info.Height));
        var scaled = codec.GetScaledDimensions(desired);
        using var decoded = new SKBitmap(new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var result = codec.GetPixels(decoded.Info, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return new("Failed", info.Width, info.Height, null, null, result.ToString());
        if (result == SKCodecResult.IncompleteInput)
            return new("Failed", info.Width, info.Height, null, null, "truncated input");

        using var m = Render(decoded, origin, orientedW, orientedH, scaled, Sizes.M);
        using var s = Render(m, SKEncodedOrigin.TopLeft, m.Width, m.Height, new SKSizeI(m.Width, m.Height), Sizes.S);
        return new("Ready", info.Width, info.Height, Encode(s), Encode(m), $"origin={origin}");
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, Sizes.WebpQuality);
        return data.ToArray();
    }

    // Draws `source` (already decoded at `decodedSize`) rotated/flipped by `origin` and scaled so the long side is <= `limit`.
    private static SKBitmap Render(SKBitmap source, SKEncodedOrigin origin, int orientedW, int orientedH, SKSizeI decodedSize, int limit)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var w = source.Width;
        var h = source.Height;
        var ow = swap ? h : w;
        var oh = swap ? w : h;
        var scale = Math.Min(1f, (float)limit / Math.Max(ow, oh)); // never enlarge
        var tw = Math.Max(1, (int)Math.Round(ow * scale));
        var th = Math.Max(1, (int)Math.Round(oh * scale));

        // source (x, y) -> oriented (x', y'): the 8 EXIF cases.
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

        var output = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(output);
        canvas.Scale(scale);
        canvas.Concat(in matrix);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return output;
    }
}

internal sealed class MagickGenerator : IThumbnailGenerator
{
    public MagickGenerator(int threads)
    {
        ResourceLimits.Thread = (ulong)threads;
        ResourceLimits.Area = 1UL << 30;     // a safety net behind our own pixel check
        ResourceLimits.Memory = 2UL << 30;
    }

    public ThumbnailOutcome Generate(string path, long maxPixels)
    {
        MagickImageInfo info;
        try
        {
            info = new MagickImageInfo(path);
        }
        catch (MagickMissingDelegateErrorException e)
        {
            return new("Unsupported", 0, 0, null, null, "missing delegate: " + e.Message);
        }
        catch (MagickCorruptImageErrorException e)
        {
            return new("Unsupported", 0, 0, null, null, "not an image: " + e.Message);
        }

        if ((long)info.Width * info.Height > maxPixels)
            return new("TooLarge", (int)info.Width, (int)info.Height, null, null, $"{(long)info.Width * info.Height / 1_000_000} MP");

        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        // JPEG: let the decoder shrink while reading (the equivalent of Skia's scaled decode).
        settings.SetDefine("jpeg:size", $"{Sizes.M * 2}x{Sizes.M * 2}");
        // ImageMagick reports a truncated or damaged file as a warning and returns what it could decode (a grey picture):
        // a thumbnail of that is wrong, so any warning fails the task.
        using var image = new MagickImage();
        string? warning = null;
        image.Warning += (_, e) => warning ??= e.Message;
        image.Read(path, settings);
        if (warning is not null)
            return new("Failed", (int)info.Width, (int)info.Height, null, null, "warning: " + warning.Replace('\t', ' ').Replace('\n', ' '));
        image.AutoOrient();
        image.Strip();

        using var m = (MagickImage)image.Clone();
        m.Thumbnail(new MagickGeometry((uint)Sizes.M, (uint)Sizes.M) { Greater = true });
        var mBytes = Encode(m);
        using var s = (MagickImage)m.Clone();
        s.Thumbnail(new MagickGeometry((uint)Sizes.S, (uint)Sizes.S) { Greater = true });
        return new("Ready", (int)info.Width, (int)info.Height, Encode(s), mBytes, $"format={info.Format} depth={image.Depth}");
    }

    private static byte[] Encode(MagickImage image)
    {
        image.Format = MagickFormat.WebP;
        image.Quality = Sizes.WebpQuality;
        return image.ToByteArray();
    }
}
