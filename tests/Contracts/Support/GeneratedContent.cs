using System.Security.Cryptography;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests.Support;

/// <summary>
/// Deterministic pseudo-random content of any size that is never held in memory: it can be streamed twice (once to compute the
/// <see cref="Hash"/>, once to store it) and compared on the way back. Shared (by link) with the S1 harness.
/// </summary>
public sealed class GeneratedContent
{
    private readonly int _seed;
    private BlobHash? _hash;

    public GeneratedContent(long size, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        Size = size;
        _seed = seed;
    }

    public long Size { get; }

    /// <summary>SHA-256 of the content (computed once, by streaming it).</summary>
    public BlobHash Hash => _hash ??= ComputeHash();

    public Stream Open() => new GeneratedStream(Size, _seed);

    private BlobHash ComputeHash()
    {
        using var stream = Open();
        return BlobHash.FromBytes(SHA256.HashData(stream));
    }

    /// <summary>Hash and length of <c>length</c> bytes of the content from <c>offset</c> (clamped to the end), by skipping and taking.</summary>
    public async Task<(BlobHash Hash, long Length)> HashRangeAsync(long offset, long length, CancellationToken ct = default)
    {
        await using var stream = Open();
        var buffer = new byte[256 * 1024];
        var toSkip = offset;
        while (toSkip > 0)
        {
            var skipped = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, toSkip)), ct);
            if (skipped == 0)
                break;
            toSkip -= skipped;
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        while (total < length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - total)), ct);
            if (read == 0)
                break;
            sha.AppendData(buffer, 0, read);
            total += read;
        }

        return (BlobHash.FromBytes(sha.GetHashAndReset()), total);
    }

    public static BlobHash HashOf(ReadOnlySpan<byte> content) => BlobHash.FromBytes(SHA256.HashData(content));

    /// <summary>Hashes a stream to its end and returns its hash and the number of bytes read.</summary>
    public static async Task<(BlobHash Hash, long Length)> HashAsync(Stream stream, CancellationToken ct = default)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
        }

        return (BlobHash.FromBytes(sha.GetHashAndReset()), total);
    }

    private sealed class GeneratedStream : Stream
    {
        private const int BlockSize = 1024 * 1024;

        private readonly byte[] _block = new byte[BlockSize];
        private readonly long _size;
        private long _position;

        public GeneratedStream(long size, int seed)
        {
            _size = size;
            new Random(seed).NextBytes(_block);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var wanted = (int)Math.Min(buffer.Length, _size - _position);
            if (wanted <= 0)
                return 0;
            var blockIndex = _position / BlockSize;
            var inBlock = (int)(_position % BlockSize);
            var n = Math.Min(wanted, BlockSize - inBlock);
            _block.AsSpan(inBlock, n).CopyTo(buffer);
            // Make every block different so that engines cannot deduplicate or compress it away.
            var counter = BitConverter.GetBytes(blockIndex);
            for (var i = 0; i < counter.Length; i++)
            {
                var at = i - inBlock;
                if (at >= 0 && at < n)
                    buffer[at] ^= counter[i];
            }

            _position += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer.AsSpan(offset, count)));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
