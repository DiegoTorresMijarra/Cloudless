using System.Buffers;
using System.Net;
using System.Runtime.ExceptionServices;

namespace DeviceCloud.Client.Tus;

/// <summary>
/// The body of one <c>PATCH</c>: streams the bytes from the source through the limiter, and cancels the request when the connection stops
/// taking them or answering. The time spent waiting for the limiter does not count.
/// </summary>
internal sealed class ChunkContent : HttpContent
{
    private const int BlockSize = 64 * 1024;

    private readonly IUploadSource _source;
    private readonly IBandwidthLimiter _limiter;
    private readonly long _offset;
    private readonly long _length;
    private readonly IProgress<long>? _progress;
    private readonly ITimer _watchdog;
    private readonly TimeSpan _stall;
    private readonly TimeSpan _answer;

    public ChunkContent(IUploadSource source, IBandwidthLimiter limiter, long offset, long length, IProgress<long>? progress,
        ITimer watchdog, TimeSpan stall, TimeSpan answer)
    {
        (_source, _limiter, _offset, _length, _progress) = (source, limiter, offset, length, progress);
        (_watchdog, _stall, _answer) = (watchdog, stall, answer);
        Headers.ContentType = new("application/offset+octet-stream");
        Headers.ContentLength = length;
    }

    /// <summary>A failure of the source: the request fails with it and is not retried.</summary>
    public ExceptionDispatchInfo? SourceError { get; private set; }

    protected override bool TryComputeLength(out long length)
    {
        length = _length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        Arm(Timeout.InfiniteTimeSpan);
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            var content = await FromSourceAsync(() => _source.OpenAsync(_offset, cancellationToken), cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                long sent = 0;
                while (sent < _length)
                {
                    var wanted = (int)Math.Min(BlockSize, _length - sent);
                    var read = await FromSourceAsync(() => content.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).AsTask(),
                        cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        SourceError = ExceptionDispatchInfo.Capture(new InvalidDataException("The content is shorter than the upload."));
                        SourceError.Throw();
                    }

                    await _limiter.WaitAsync(read, cancellationToken).ConfigureAwait(false);
                    Arm(_stall);
                    await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    Arm(Timeout.InfiniteTimeSpan);
                    sent += read;
                    _progress?.Report(_offset + sent);
                }
            }

            Arm(_answer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void Arm(TimeSpan due) => _watchdog.Change(due, Timeout.InfiniteTimeSpan);

    private async Task<T> FromSourceAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            SourceError = ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }
}
