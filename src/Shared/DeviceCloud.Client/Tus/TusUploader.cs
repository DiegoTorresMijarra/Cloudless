using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client.Tus;

/// <summary>
/// The tus client of the backup (cliente-dotnet.md 5). It reports a result only when the server said so, and gives up with the last error
/// after <see cref="MaxAttempts"/> failures in a row that did not advance the upload.
/// </summary>
public sealed class TusUploader(DeviceCloudChannel channel) : ITusUploader
{
    private const int MaxAttempts = 5;
    private const string TusVersion = "1.0.0";

    private static readonly TimeSpan NoProgress = TimeSpan.FromSeconds(60);

    /// <summary>The answer to the last chunk takes as long as the server needs to store the file.</summary>
    private static readonly TimeSpan FinalAnswer = TimeSpan.FromMinutes(5);

    private readonly BackupProtocolClient _protocol = new(channel);

    public Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter,
        IProgress<long>? progress, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Size);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Math.Min(request.MaxPatchBytes, request.ChunkMaxBytes));
        return new Transfer(this, channel, request, source, limiter, progress, ct).RunAsync();
    }

    private enum Step
    {
        Create,
        Head,
        Send,
        Status,
    }

    private sealed class Transfer(
        TusUploader owner, DeviceCloudChannel channel, TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter,
        IProgress<long>? progress, CancellationToken ct)
    {
        private Step _step;
        private Uri? _location;
        private long _offset;
        private long _reached;
        private int _failures;
        private int _polls;
        private Exception? _sourceError;

        private bool SendingLastChunk => _offset + ChunkLength == request.Size;

        private long ChunkLength => Math.Min(Math.Min(request.MaxPatchBytes, request.ChunkMaxBytes), request.Size - _offset);

        public async Task<TusUploadOutcome> RunAsync()
        {
            if (request.Location is { } saved)
            {
                _location = Follow(saved);
                _step = Step.Head;
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                // An orderly stop lets the request in course end and starts no other that carries the file.
                if (_step is Step.Create or Step.Send)
                    request.Stop.ThrowIfCancellationRequested();
                try
                {
                    var outcome = _step switch
                    {
                        Step.Create => await CreateAsync().ConfigureAwait(false),
                        Step.Head => await HeadAsync().ConfigureAwait(false),
                        Step.Send => await SendAsync().ConfigureAwait(false),
                        _ => await StatusAsync().ConfigureAwait(false),
                    };
                    if (outcome is not null) return outcome;
                }
                catch (ProtocolException e)
                {
                    var outcome = await RefusedAsync(e).ConfigureAwait(false);
                    if (outcome is not null) return outcome;
                }
                catch (Exception e) when (e != _sourceError && e is HttpRequestException or IOException or OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    // The answer to the last chunk may be the only thing that was lost: ask before sending again.
                    var next = _step == Step.Status || (_step == Step.Send && SendingLastChunk) ? Step.Status : Resume();
                    await FailedAsync(e, null).ConfigureAwait(false);
                    _step = next;
                }
            }
        }

        private Step Resume() => _location is null ? Step.Create : Step.Head;

        private async Task<TusUploadOutcome?> CreateAsync()
        {
            using var message = Message(HttpMethod.Post, new Uri("uploads", UriKind.Relative));
            message.Headers.Add("Upload-Length", request.Size.ToString(CultureInfo.InvariantCulture));
            message.Headers.Add("Upload-Metadata", Metadata());
            using var response = await channel.Http.SendAsync(message, ct).ConfigureAwait(false);
            var created = response.Headers.Location
                ?? throw new InvalidDataException("The server created a resource without telling where it is.");
            await MoveToAsync(created).ConfigureAwait(false);
            _offset = 0;
            _step = request.Size == 0 ? Step.Status : Step.Send;
            return Result(response) is { } result ? new TusUploadOutcome(result) : null;
        }

        private async Task<TusUploadOutcome?> HeadAsync()
        {
            using var message = Message(HttpMethod.Head, _location!);
            using var response = await channel.Http.SendAsync(message, ct).ConfigureAwait(false);
            Confirm(Offset(response) ?? throw new InvalidDataException("The server did not tell the offset of the upload."));
            _step = _offset == request.Size ? Step.Status : Step.Send;
            return null;
        }

        private async Task<TusUploadOutcome?> SendAsync()
        {
            var length = ChunkLength;
            var last = SendingLastChunk;
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var watchdog = channel.Time.CreateTimer(
                static state => ((CancellationTokenSource)state!).Cancel(), stalled, NoProgress, Timeout.InfiniteTimeSpan);
            var content = new ChunkContent(source, limiter, _offset, length, progress, watchdog, NoProgress, last ? FinalAnswer : NoProgress);
            using var message = Message(HttpMethod.Patch, _location!);
            message.Headers.Add("Upload-Offset", _offset.ToString(CultureInfo.InvariantCulture));
            message.Content = content;

            HttpResponseMessage response;
            try
            {
                response = await channel.Http.SendAsync(message, stalled.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                _sourceError = content.SourceError?.SourceException;
                content.SourceError?.Throw();
                throw;
            }
            finally
            {
                // The timer must not fire into the disposed source.
                watchdog.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }

            using (response)
            {
                if (last && Result(response) is { } result) return new TusUploadOutcome(result);
                var offset = Offset(response);
                if (offset is null || offset <= _offset || offset > _offset + length)
                {
                    await FailedAsync(new InvalidDataException("The server did not confirm the bytes of the chunk."), null).ConfigureAwait(false);
                    _step = Step.Head;
                    return null;
                }

                Confirm(offset.Value);
                // A complete upload without a result is not a confirmation.
                _step = _offset == request.Size ? Step.Status : Step.Send;
                return null;
            }
        }

        private async Task<TusUploadOutcome?> StatusAsync()
        {
            var status = await owner._protocol.GetUploadAsync(request.UploadId, ct).ConfigureAwait(false);
            if (status.State is "received" or "pending_retry" or "failed")
                status = await owner._protocol.FinalizeUploadAsync(request.UploadId, ct).ConfigureAwait(false);

            switch (status.State)
            {
                case "committed" or "hash_mismatch" or "cancelled":
                    return Terminal(status);
                case "waiting" or "ready":
                    _location = null;
                    await FailedAsync(new InvalidDataException("The server lost the resource of the upload."), null, immediate: true).ConfigureAwait(false);
                    _step = Step.Create;
                    return null;
                case "receiving":
                    await FailedAsync(new InvalidDataException("The server did not record the whole upload."), null, immediate: true).ConfigureAwait(false);
                    _step = Resume();
                    return null;
                case "finalizing":
                    await DelayAsync(TimeSpan.FromSeconds(Math.Min(10, 1 << Math.Min(_polls++, 4)))).ConfigureAwait(false);
                    return null;
                default:
                    await FailedAsync(new InvalidDataException($"The upload is still {status.State}."), null).ConfigureAwait(false);
                    return null;
            }
        }

        private async Task<TusUploadOutcome?> RefusedAsync(ProtocolException e)
        {
            var status = (int)e.Status;
            if (status == 460 || e.Code == ProtocolErrorCodes.HashMismatch)
                return new TusUploadOutcome(TusUploadResult.HashMismatch);
            if (status == 410)
                return await GoneAsync().ConfigureAwait(false);

            if (status == 429 && e.Code is ProtocolErrorCodes.TooManyUploads or ProtocolErrorCodes.TooManyOpenUploads)
            {
                await DelayAsync(e.RetryAfter ?? TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                return null;
            }

            switch (_step)
            {
                case Step.Create when status == 409 && e.Code == ProtocolErrorCodes.UploadInProgress && e.Location is { } location:
                    await MoveToAsync(location).ConfigureAwait(false);
                    await FailedAsync(e, null, immediate: true).ConfigureAwait(false);
                    _step = Step.Head;
                    return null;
                case Step.Head or Step.Send when status == 404:
                    var next = Step.Head;
                    if (_step == Step.Head)
                    {
                        (_location, next) = (null, Step.Create);
                    }

                    await FailedAsync(e, null, immediate: true).ConfigureAwait(false);
                    _step = next;
                    return null;
                // An offset that does not match (no code), a finalization under way or a token rejected in mid stream.
                case Step.Send when status is 409 or 401:
                    var after = status == 409 && e.Code is not null ? Step.Status : Step.Head;
                    await FailedAsync(e, null, immediate: true).ConfigureAwait(false);
                    _step = after;
                    return null;
                default:
                    if (status < 500 && !e.Retryable)
                        ExceptionDispatchInfo.Throw(e);
                    var resume = _step == Step.Status || (_step == Step.Send && SendingLastChunk)
                        || e.Code is ProtocolErrorCodes.BlobUnavailable or ProtocolErrorCodes.StorageBusy
                        ? Step.Status
                        : Resume();
                    await FailedAsync(e, e.RetryAfter).ConfigureAwait(false);
                    _step = resume;
                    return null;
            }
        }

        /// <summary><c>410</c>: the upload is over; only its status says how it ended.</summary>
        private async Task<TusUploadOutcome> GoneAsync()
        {
            try
            {
                var status = await owner._protocol.GetUploadAsync(request.UploadId, ct).ConfigureAwait(false);
                return status.State is "committed" or "hash_mismatch" ? Terminal(status) : new TusUploadOutcome(TusUploadResult.Gone);
            }
            catch (ProtocolException e) when (e.Status == HttpStatusCode.NotFound)
            {
                return new TusUploadOutcome(TusUploadResult.Gone);
            }
        }

        private static TusUploadOutcome Terminal(UploadStatusDto status) => status.State switch
        {
            "committed" => new TusUploadOutcome(Parse(status.Result), status.VersionId),
            "hash_mismatch" => new TusUploadOutcome(TusUploadResult.HashMismatch),
            _ => new TusUploadOutcome(TusUploadResult.Gone),
        };

        private static TusUploadResult Parse(string? result) => result switch
        {
            "created" => TusUploadResult.Created,
            "unchanged" => TusUploadResult.Unchanged,
            "superseded" => TusUploadResult.Superseded,
            _ => throw new InvalidDataException($"Unknown upload result '{result}'."),
        };

        private static TusUploadResult? Result(HttpResponseMessage response) =>
            response.Headers.TryGetValues(ProtocolHeaders.UploadResult, out var values) ? Parse(values.First()) : null;

        private long? Offset(HttpResponseMessage response) =>
            response.Headers.TryGetValues("Upload-Offset", out var values)
                && long.TryParse(values.First(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                && offset <= request.Size
                ? offset
                : null;

        private void Confirm(long offset)
        {
            _offset = offset;
            if (offset > _reached)
            {
                (_reached, _failures) = (offset, 0);
            }
        }

        private async Task FailedAsync(Exception error, TimeSpan? retryAfter, bool immediate = false)
        {
            if (++_failures >= MaxAttempts)
                ExceptionDispatchInfo.Throw(error);
            if (immediate && _failures == 1)
                return;
            await DelayAsync(retryAfter ?? TimeSpan.FromSeconds(1 << (_failures - 1))).ConfigureAwait(false);
        }

        private Task DelayAsync(TimeSpan delay) => Task.Delay(delay, channel.Time, ct);

        private async Task MoveToAsync(Uri location)
        {
            _location = Follow(location);
            if (request.LocationCreated is { } report)
                await report(_location, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// A resource is only followed on one of the servers of the channel; it is kept relative, so that it also works through the others.
        /// </summary>
        private Uri Follow(Uri location)
        {
            // OriginalString: on Unix a path such as /uploads/x would otherwise be read as a file URI.
            var absolute = new Uri(channel.Servers[0], location.OriginalString);
            var path = absolute.AbsolutePath;
            var start = path.LastIndexOf("uploads/", StringComparison.Ordinal);
            var id = start < 0 ? "" : path[(start + "uploads/".Length)..];
            var ours = channel.Servers.Any(server =>
                Uri.Compare(server, absolute, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0);
            if (!ours || id.Length == 0 || id.Contains('/'))
                throw new InvalidDataException("The server pointed the upload somewhere else.");
            return new Uri("uploads/" + id, UriKind.Relative);
        }

        private static HttpRequestMessage Message(HttpMethod method, Uri uri)
        {
            var message = new HttpRequestMessage(method, uri);
            message.Headers.Add("Tus-Resumable", TusVersion);
            return message;
        }

        private string Metadata() => string.Join(",", new (string Key, string Value)[]
        {
            (TusMetadataKeys.UploadId, request.UploadId),
            (TusMetadataKeys.RunId, request.RunId.ToString()),
            (TusMetadataKeys.NodePath, request.NodePath),
            (TusMetadataKeys.Sha256, request.Sha256),
            (TusMetadataKeys.Size, request.Size.ToString(CultureInfo.InvariantCulture)),
            (TusMetadataKeys.Mtime, request.Mtime.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)),
        }.Select(field => $"{field.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(field.Value))}"));
    }
}
