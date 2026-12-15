using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace S3.TusSim;

public sealed record TusSimOptions(
    Uri Server,
    int ChunkBytes = 8 * 1024 * 1024,
    /// <summary>Injected cut: the connection is aborted in the middle of a PATCH every N bytes put on the wire (0 = never).</summary>
    long CutEveryBytes = 0,
    /// <summary>Flips the byte at this file offset on the wire while the declared SHA-256 stays that of the original content.</summary>
    long? TamperAtOffset = null,
    int MaxRetriesPerFile = 200,
    TimeSpan? RetryDelay = null,
    /// <summary>Upload rate limit in bytes per second across the whole run (0 = unlimited); lets a run last long enough for cut-network.sh.</summary>
    long RateLimitBytesPerSecond = 0);

public sealed record UploadMetrics(
    int Files, int FilesCompleted, int FilesRejected, int Cuts, int Resumptions,
    long FileBytes, long BytesOnWire, long BytesRetransmitted, TimeSpan Elapsed)
{
    public double ThroughputMiBPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : FileBytes / 1048576.0 / Elapsed.TotalSeconds;
}

/// <summary>
/// Simulates the Android plugin's tus client with plain HTTP (no tus library): POST creation, PATCH by chunks, and after any
/// transport failure HEAD to read Upload-Offset and PATCH again from there. «Retransmitted» = bytes put on the wire minus the
/// bytes of the files, i.e. what was sent and had to be sent again after a cut.
/// </summary>
public sealed class TusSimClient(HttpClient http, TusSimOptions options)
{
    private const string Tus = "1.0.0";
    private TusSimOptions Options => options;
    private long _wire;
    private long _wireSinceCut;
    private int _cuts;
    private int _resumptions;
    private readonly Stopwatch _paceClock = Stopwatch.StartNew();

    public async Task<UploadMetrics> UploadDirectoryAsync(string directory, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(directory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "MANIFEST.sha256").Order(StringComparer.Ordinal).ToList();
        int completed = 0, rejected = 0;
        long fileBytes = 0;
        var clock = Stopwatch.StartNew();
        foreach (var file in files)
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            fileBytes += new FileInfo(file).Length;
            if (await UploadFileAsync(file, rel, ct)) completed++; else rejected++;
        }
        clock.Stop();
        var completedBytes = fileBytes; // retransmission is reported for the whole set, rejected files included
        return new UploadMetrics(files.Count, completed, rejected, _cuts, _resumptions, fileBytes, _wire, _wire - completedBytes, clock.Elapsed);
    }

    /// <returns>true if the upload completed; false if the server rejected it (460).</returns>
    public async Task<bool> UploadFileAsync(string path, string relPath, CancellationToken ct = default)
    {
        var size = new FileInfo(path).Length;
        string sha;
        await using (var fs = File.OpenRead(path)) sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));

        var location = await CreateAsync(size, sha, relPath, ct);
        long offset = 0;
        var failures = 0;
        var delay = options.RetryDelay ?? TimeSpan.FromSeconds(1);
        while (offset < size)
        {
            try
            {
                var response = await PatchAsync(location, path, offset, size, ct);
                if ((int)response.StatusCode == 460) return false;
                response.EnsureSuccessStatusCode();
                offset = long.Parse(response.Headers.GetValues("Upload-Offset").First());
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or CutException && !ct.IsCancellationRequested)
            {
                if (++failures > options.MaxRetriesPerFile) throw;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                offset = await HeadOffsetAsync(location, ct, delay);
                _resumptions++;
            }
        }
        return true;
    }

    private async Task<Uri> CreateAsync(long size, string sha, string relPath, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/files");
        request.Headers.Add("Tus-Resumable", Tus);
        request.Headers.Add("Upload-Length", size.ToString());
        request.Headers.Add("Upload-Metadata", $"sha256 {B64(sha)},relpath {B64(relPath)}");
        var delay = options.RetryDelay ?? TimeSpan.FromSeconds(1);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var clone = new HttpRequestMessage(HttpMethod.Post, "/files");
                foreach (var h in request.Headers) clone.Headers.Add(h.Key, h.Value);
                using var response = await http.SendAsync(clone, ct);
                response.EnsureSuccessStatusCode();
                return new Uri(http.BaseAddress!, response.Headers.Location!);
            }
            catch (HttpRequestException) when (attempt < options.MaxRetriesPerFile && !ct.IsCancellationRequested)
            {
                await Task.Delay(delay, ct);
            }
        }
    }

    private async Task<long> HeadOffsetAsync(Uri location, CancellationToken ct, TimeSpan delay)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, location);
                request.Headers.Add("Tus-Resumable", Tus);
                using var response = await http.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                return long.Parse(response.Headers.GetValues("Upload-Offset").First());
            }
            catch (HttpRequestException) when (attempt < options.MaxRetriesPerFile && !ct.IsCancellationRequested)
            {
                await Task.Delay(delay, ct);
            }
        }
    }

    private async Task<HttpResponseMessage> PatchAsync(Uri location, string path, long offset, long size, CancellationToken ct)
    {
        var length = Math.Min(options.ChunkBytes, size - offset);
        var request = new HttpRequestMessage(HttpMethod.Patch, location) { Content = new ChunkContent(this, path, offset, length) };
        request.Headers.Add("Tus-Resumable", Tus);
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return await http.SendAsync(request, ct);
    }

    private async Task PaceAsync()
    {
        if (options.RateLimitBytesPerSecond <= 0) return;
        var due = TimeSpan.FromSeconds((double)_wire / options.RateLimitBytesPerSecond);
        var wait = due - _paceClock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
    }

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    internal sealed class CutException(string message) : IOException(message);

    private sealed class ChunkContent(TusSimClient owner, string path, long offset, long length) : HttpContent
    {
        protected override bool TryComputeLength(out long len) { len = length; return true; }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[64 * 1024];
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, true);
            fs.Seek(offset, SeekOrigin.Begin);
            var fileOffset = offset;
            for (var left = length; left > 0;)
            {
                var n = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
                if (n == 0) break;
                var tamper = owner.Options.TamperAtOffset;
                if (tamper is { } t && t >= fileOffset && t < fileOffset + n) buffer[t - fileOffset] ^= 0xFF;
                var cutEvery = owner.Options.CutEveryBytes;
                if (cutEvery > 0 && owner._wireSinceCut + n >= cutEvery)
                {
                    // Put on the wire only up to the cut point, then abort the connection (what a network cut looks like to the server).
                    var part = (int)(cutEvery - owner._wireSinceCut);
                    await stream.WriteAsync(buffer.AsMemory(0, part));
                    await stream.FlushAsync();
                    owner._wire += part;
                    owner._wireSinceCut = 0;
                    owner._cuts++;
                    throw new CutException("injected cut");
                }
                await stream.WriteAsync(buffer.AsMemory(0, n));
                owner._wire += n;
                await owner.PaceAsync();
                owner._wireSinceCut += n;
                fileOffset += n;
                left -= n;
            }
        }
    }
}
