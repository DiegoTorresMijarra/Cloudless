using DeviceCloud.Identity.Contracts;
using System.IO.Compression;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary><c>[Fact]</c> that only runs with <c>DC_RUN_PERFORMANCE=1</c>: it writes more than 4 GiB to the temporary folder.</summary>
public sealed class LargeZipFactAttribute : FactAttribute
{
    public LargeZipFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("DC_RUN_PERFORMANCE") != "1")
            Skip = "Writes more than 4 GiB: set DC_RUN_PERFORMANCE=1 to run it (issue 0142).";
    }
}

public class ZipLargeFileTests
{
    [LargeZipFact]
    public async Task A_file_over_4_GiB_is_readable_from_an_archive_written_to_a_non_seekable_output()
    {
        const long size = (4L << 30) + 1024;
        var path = Path.GetTempFileName();
        try
        {
            var plan = new ZipEntryPlan("big.bin", BlobHash.FromBytes(new byte[32]), Guid.NewGuid(), Guid.NewGuid(), size, DateTimeOffset.UnixEpoch);
            var ticket = new ZipContentTicket(default(CurrentPrincipal)!, Guid.NewGuid(), Guid.NewGuid(), "x.zip", [plan]);
            using var download = new ZipDownload(ticket, (_, _) => Task.FromResult<Stream>(new Zeros(size)), 100, long.MaxValue, null);

            await using (var file = File.Create(path))
                await download.WriteAsync(new Forward(file), _ => Task.FromResult(true), default);

            using var zip = ZipFile.OpenRead(path);
            var entry = Assert.Single(zip.Entries);
            Assert.Equal((size, size), (entry.Length, entry.CompressedLength));
            await using var content = entry.Open();
            var buffer = new byte[1 << 20];
            var total = 0L;
            int read;
            while ((read = await content.ReadAsync(buffer)) > 0)
                total += read;
            Assert.Equal(size, total);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A given number of zero bytes, without keeping them.</summary>
    private sealed class Zeros(long length) : Stream
    {
        private long _left = length;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var read = (int)Math.Min(buffer.Length, _left);
            buffer[..read].Clear();
            _left -= read;
            return read;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => new(Read(buffer.Span));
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

    /// <summary>Like the body of an HTTP response: it can only be appended to.</summary>
    private sealed class Forward(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
