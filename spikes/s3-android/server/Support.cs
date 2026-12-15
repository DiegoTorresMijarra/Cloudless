namespace S3.TusServer;

public sealed class Stats
{
    public long PatchRequests;
    public long BytesReceived;
    public int Completed;
    public int Rejected;
    public long HashMilliseconds;

    public object Snapshot() => new { patchRequests = PatchRequests, bytesReceived = BytesReceived, completed = Completed, rejected = Rejected, hashMilliseconds = HashMilliseconds };

    public void Reset() { PatchRequests = 0; BytesReceived = 0; Completed = 0; Rejected = 0; HashMilliseconds = 0; }
}

/// <summary>Counts the bytes the server really received, to compare with what the client put on the wire.</summary>
public sealed class CountingStream(Stream inner, Action<long> onRead) : Stream
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var n = await inner.ReadAsync(buffer, ct);
        if (n > 0) onRead(n);
        return n;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); if (n > 0) onRead(n); return n; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
