using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Client.Tus;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Opens the files of a source the way the scanner reads them: inside the source and never through a link.</summary>
internal static class SourceFiles
{
    /// <summary>The path and facts of a file of a source; null if the root of the source is not there.</summary>
    public static async Task<(LocalPath Path, FsEntry Entry)?> FindAsync(
        IFileSystem files, LocalPath root, string relativePath, CancellationToken ct)
    {
        var entry = await files.StatAsync(root, ct);
        if (entry is null)
            return null;

        var path = root;

        // A source may be a single file; its only entry is the file itself.
        if (entry.Type != FsEntryType.File)
        {
            foreach (var segment in relativePath.Split('/'))
            {
                if (entry.Type != FsEntryType.Directory)
                    throw new UnsafePathException(path, entry.Type == FsEntryType.Link ? UnsafePathReason.Link : UnsafePathReason.NotADirectory);
                path = path.Append(segment);
                entry = await files.StatAsync(path, ct) ?? throw new FileNotFoundException(null, path.ToString());
            }
        }

        if (entry.Type != FsEntryType.File)
            throw new UnsafePathException(path, entry.Type == FsEntryType.Link ? UnsafePathReason.Link : UnsafePathReason.NotADirectory);
        return (path, entry);
    }
}

/// <summary>
/// The content of one upload: exactly the planned size. A file that changed gives a content whose hash the server
/// rejects, never a short or a long request.
/// </summary>
internal sealed class UploadSource(IFileSystem files, LocalPath root, string relativePath, long size) : IUploadSource
{
    /// <summary>What went wrong reading the file, to tell it apart from a failure of the network.</summary>
    public Exception? Error { get; private set; }

    public async Task<Stream> OpenAsync(long offset, CancellationToken ct)
    {
        try
        {
            var found = await SourceFiles.FindAsync(files, root, relativePath, ct)
                ?? throw new DirectoryNotFoundException($"The source is not there: {root}");
            var handle = await files.OpenReadAsync(found.Path, ct);
            var content = new FixedLengthStream(this, handle, size - offset);
            try
            {
                await content.SkipAsync(offset, ct);
                return content;
            }
            catch
            {
                await content.DisposeAsync();
                throw;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = e;
            throw;
        }
    }

    private sealed class FixedLengthStream(UploadSource owner, ReadHandle handle, long length) : Stream
    {
        private long _left = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length { get; } = length;

        public override long Position
        {
            get => Length - _left;
            set => throw new NotSupportedException();
        }

        public async Task SkipAsync(long offset, CancellationToken ct)
        {
            if (handle.Content.CanSeek)
            {
                handle.Content.Position = Math.Min(offset, handle.Content.Length);
                return;
            }

            var buffer = new byte[81920];
            int read;
            while (offset > 0 && (read = await handle.Content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(offset, buffer.Length)), ct)) > 0)
                offset -= read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var wanted = (int)Math.Min(buffer.Length, _left);
            if (wanted == 0)
                return 0;
            try
            {
                var read = await handle.Content.ReadAsync(buffer[..wanted], cancellationToken);
                return Took(buffer.Span[..wanted], read);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                owner.Error = e;
                throw;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var wanted = (int)Math.Min(count, _left);
            if (wanted == 0)
                return 0;
            try
            {
                return Took(buffer.AsSpan(offset, wanted), handle.Content.Read(buffer, offset, wanted));
            }
            catch (Exception e)
            {
                owner.Error = e;
                throw;
            }
        }

        private int Took(Span<byte> wanted, int read)
        {
            // The file is now shorter: fill with zeros and let the hash fail.
            if (read == 0)
            {
                wanted.Clear();
                read = wanted.Length;
            }

            _left -= read;
            return read;
        }

        public override async ValueTask DisposeAsync()
        {
            await handle.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                handle.DisposeAsync().AsTask().GetAwaiter().GetResult();
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
