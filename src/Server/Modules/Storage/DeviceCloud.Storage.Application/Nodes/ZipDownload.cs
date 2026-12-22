using System.IO.Compression;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The access was lost while the ZIP was being written: the response has to be cut.</summary>
public sealed class ZipRevokedException() : Exception("The access to the content of the ZIP was revoked during the download.");

/// <summary>
/// A ZIP ready to be written (issue 0142, storage.md 12.5): no compression, UTF-8 names, Zip64 when needed, nothing kept in memory or on disk.
/// It holds the slot of the download until it is disposed.
/// </summary>
public sealed class ZipDownload(
    ZipContentTicket ticket, Func<ZipEntryPlan, CancellationToken, Task<Stream>> open, int recheckEveryFiles, long recheckEveryBytes, IDisposable? lease) : IDisposable
{
    private const int BufferSize = 128 * 1024;

    // The range of the DOS date of the format.
    private static readonly DateTime Oldest = new(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newest = new(2107, 12, 31, 23, 59, 58, DateTimeKind.Utc);

    public ZipContentTicket Ticket => ticket;

    public void Dispose() => lease?.Dispose();

    /// <summary>
    /// Writes the archive to <paramref name="output"/>, asking <paramref name="stillAllowed"/> every N files or bytes. Any failure leaves the
    /// archive without its central directory, so it can never pass for a complete one.
    /// </summary>
    public async Task WriteAsync(Stream output, Func<CancellationToken, Task<bool>> stillAllowed, CancellationToken ct)
    {
        var files = 0;
        var bytes = 0L;
        var buffer = new byte[BufferSize];

        async Task RecheckAsync()
        {
            if (!await stillAllowed(ct))
                throw new ZipRevokedException();
            files = 0;
            bytes = 0;
        }

        // The async API of ZipArchive still writes the data descriptor of each entry synchronously, which a response body refuses.
        var deferred = new DeferredWriteStream(output);
        // Deliberately not disposed on failure: disposing writes the central directory.
        var archive = await ZipArchive.CreateAsync(deferred, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        foreach (var plan in ticket.Entries)
        {
            if (files >= recheckEveryFiles)
                await RecheckAsync();

            var entry = archive.CreateEntry(plan.Path, CompressionLevel.NoCompression);
            var modified = plan.ModifiedAt.UtcDateTime;
            entry.LastWriteTime = new DateTimeOffset(modified < Oldest ? Oldest : modified > Newest ? Newest : modified);
            if (plan.Blob is null)
                continue;

            await using var content = await open(plan, ct);
            var target = await entry.OpenAsync(ct);
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                bytes += read;
                if (bytes >= recheckEveryBytes)
                    await RecheckAsync();
            }
            // Only on success: closing an entry finishes it.
            await target.DisposeAsync();
            files++;
        }
        await archive.DisposeAsync();
        await deferred.FlushAsync(ct);
    }

    /// <summary>Keeps what is written synchronously (a few bytes per entry) and sends it before the next asynchronous write.</summary>
    private sealed class DeferredWriteStream(Stream inner) : Stream
    {
        private readonly MemoryStream _pending = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _pending.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _pending.Write(buffer);
        public override void Flush() { }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await DrainAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await DrainAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        private async ValueTask DrainAsync(CancellationToken ct)
        {
            if (_pending.Length == 0)
                return;
            await inner.WriteAsync(_pending.GetBuffer().AsMemory(0, (int)_pending.Length), ct);
            _pending.SetLength(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
