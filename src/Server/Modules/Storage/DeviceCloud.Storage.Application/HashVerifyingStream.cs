using System.Security.Cryptography;

namespace DeviceCloud.Storage.Application;

/// <summary>
/// Read-only view of a content that hashes what passes through and, on the read that reaches <c>size</c> bytes (or at an early end of the
/// content), throws if the SHA-256 is not the expected one. So <see cref="IBlobStore.PutAsync"/> never completes an object with other
/// content (storage.md 17.3). Reads never go beyond <c>size</c> bytes.
/// </summary>
internal sealed class HashVerifyingStream(Stream inner, byte[] expectedSha256, long size) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _total;
    private bool _verified;

    /// <summary>True once the content was found not to match; the caller tells this failure from an I/O error of the engine.</summary>
    public bool Mismatched { get; private set; }

    /// <summary>Bytes handed to the reader so far: zero means the engine never read the content (it already had the object).</summary>
    public long BytesRead => _total;

    /// <summary>True once the whole content was read and matched.</summary>
    public bool Verified => _verified && !Mismatched;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => size;

    public override long Position
    {
        get => _total;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var allowed = (int)Math.Min(buffer.Length, size - _total);
        var read = allowed == 0 ? 0 : inner.Read(buffer[..allowed]);
        return After(buffer, read);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var allowed = (int)Math.Min(buffer.Length, size - _total);
        var read = allowed == 0 ? 0 : await inner.ReadAsync(buffer[..allowed], cancellationToken);
        return After(buffer.Span, read);
    }

    private int After(ReadOnlySpan<byte> buffer, int read)
    {
        if (read > 0)
        {
            _hash.AppendData(buffer[..read]);
            _total += read;
        }
        if ((_total >= size || read == 0) && !_verified)
        {
            _verified = true;
            if (_total != size || !CryptographicOperations.FixedTimeEquals(_hash.GetHashAndReset(), expectedSha256))
            {
                Mismatched = true;
                throw new InvalidDataException("hash_mismatch: the content is not the declared SHA-256.");
            }
        }
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hash.Dispose();
        base.Dispose(disposing);
    }
}
