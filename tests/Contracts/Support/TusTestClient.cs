using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace DeviceCloud.Tests.Tus;

/// <summary>
/// Minimal tus 1.0.0 client over <see cref="HttpClient"/> (issue 0115): create (optionally with the first bytes), chunked send, HEAD,
/// resume and terminate. It adds no dependency; the caller sets the default headers (authorization, <c>DeviceCloud-Protocol</c>).
/// Shared by the contract suite (Contracts) and the integration tests (linked file).
/// </summary>
public sealed class TusTestClient(HttpClient http)
{
    public const string Version = "1.0.0";
    public const string OffsetContentType = "application/offset+octet-stream";

    public HttpClient Http { get; } = http;

    public static string EncodeMetadata(IEnumerable<KeyValuePair<string, string>> metadata) =>
        string.Join(',', metadata.Select(kv => $"{kv.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(kv.Value))}"));

    public Task<HttpResponseMessage> OptionsAsync(string path, CancellationToken ct = default) =>
        Http.SendAsync(new HttpRequestMessage(HttpMethod.Options, path), ct);

    /// <summary>POST: creates a resource. <paramref name="initial"/> turns it into a creation-with-upload.</summary>
    public Task<HttpResponseMessage> CreateAsync(string path, long length, IEnumerable<KeyValuePair<string, string>>? metadata = null,
        Stream? initial = null, long? initialLength = null, string? tusVersion = null, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("Tus-Resumable", tusVersion ?? Version);
        request.Headers.TryAddWithoutValidation("Upload-Length", length.ToString());
        if (metadata is not null)
            request.Headers.TryAddWithoutValidation("Upload-Metadata", EncodeMetadata(metadata));
        if (initial is not null)
        {
            request.Content = Body(initial, initialLength);
        }
        return Http.SendAsync(request, ct);
    }

    public Task<HttpResponseMessage> HeadAsync(Uri location, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Head, location);
        request.Headers.TryAddWithoutValidation("Tus-Resumable", Version);
        return Http.SendAsync(request, ct);
    }

    public Task<HttpResponseMessage> PatchAsync(Uri location, long offset, Stream body, long? length = null, string? tusVersion = null, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, location) { Content = Body(body, length) };
        request.Headers.TryAddWithoutValidation("Tus-Resumable", tusVersion ?? Version);
        request.Headers.TryAddWithoutValidation("Upload-Offset", offset.ToString());
        return Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    public Task<HttpResponseMessage> DeleteAsync(Uri location, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, location);
        request.Headers.TryAddWithoutValidation("Tus-Resumable", Version);
        return Http.SendAsync(request, ct);
    }

    /// <summary>The current offset of the resource (HEAD), or null when the server answers anything but 200.</summary>
    public async Task<long?> OffsetAsync(Uri location, CancellationToken ct = default)
    {
        using var response = await HeadAsync(location, ct);
        return response.StatusCode == System.Net.HttpStatusCode.OK ? long.Parse(response.Headers.GetValues("Upload-Offset").Single()) : null;
    }

    /// <summary>
    /// Resumable upload: HEAD, then PATCH of at most <paramref name="chunkSize"/> bytes until <paramref name="size"/>. Returns the
    /// final offset. <paramref name="open"/> opens the source at an offset (a stream, never a buffer).
    /// </summary>
    public async Task<long> UploadAsync(Uri location, long size, long chunkSize, Func<long, Stream> open, CancellationToken ct = default)
    {
        var offset = await OffsetAsync(location, ct) ?? throw new InvalidOperationException("The resource does not answer HEAD with 200.");
        while (offset < size)
        {
            var count = Math.Min(chunkSize, size - offset);
            await using var source = open(offset);
            using var response = await PatchAsync(location, offset, new TusLimitedStream(source, count), count, ct: ct);
            if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
                throw new InvalidOperationException($"PATCH answered {(int)response.StatusCode}.");
            offset = long.Parse(response.Headers.GetValues("Upload-Offset").Single());
        }
        return offset;
    }

    private static StreamContent Body(Stream stream, long? length)
    {
        var content = new StreamContent(stream, 81920);
        content.Headers.ContentType = new MediaTypeHeaderValue(OffsetContentType);
        if (length is { } n) content.Headers.ContentLength = n;
        return content;
    }
}

/// <summary>Deterministic content generated on the fly (a stream, never a buffer); <see cref="Sha256Hex"/> streams it too.</summary>
public sealed class TusGeneratedData(long size, int seed = 7)
{
    public long Size { get; } = size;

    public Stream OpenAt(long offset) => new GeneratedStream(offset, Size - offset, seed);

    public string Sha256Hex()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = OpenAt(0);
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash.AppendData(buffer, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private sealed class GeneratedStream(long position, long remaining, int seed) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, remaining);
            for (var i = 0; i < n; i++) buffer[i] = (byte)((position + i) * 31 + seed);
            position += n;
            remaining -= n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
    }
}

/// <summary>Limits a source stream to <c>count</c> bytes (the chunk of a PATCH).</summary>
public sealed class TusLimitedStream(Stream inner, long count) : Stream
{
    private long remaining = count;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (remaining <= 0) return 0;
        var n = inner.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
        remaining -= n;
        return n;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
}

/// <summary>A source that fails after <c>failAfter</c> bytes: the connection of the PATCH is cut mid-body.</summary>
public sealed class TusCutStream(Stream inner, long failAfter) : Stream
{
    private long sent;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (sent >= failAfter) throw new IOException("The connection was cut by the test.");
        var n = inner.Read(buffer[..(int)Math.Min(buffer.Length, failAfter - sent)]);
        sent += n;
        return n;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
}
