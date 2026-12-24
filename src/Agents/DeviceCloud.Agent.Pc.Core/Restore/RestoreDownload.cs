using System.Net;
using System.Security.Cryptography;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <summary>Downloads a Version into a stream and checks that it is exactly that Version.</summary>
/// <remarks>
/// Failures of the connection leave as <see cref="HttpRequestException"/>, so that an <see cref="IOException"/> always
/// means that the content could not be written.
/// </remarks>
internal sealed class RestoreDownload(IRestoreClient client, TimeProvider time, TimeSpan retryDelay, Action busy)
{
    private const int MaxFailuresWithoutProgress = 5;
    private const int BufferSize = 128 * 1024;

    /// <summary>Null when <paramref name="target"/> holds the verified content, otherwise why it does not.</summary>
    public async Task<string?> RunAsync(Guid versionId, long size, string sha256, Stream target, CancellationToken ct)
    {
        var expected = sha256.StartsWith(ContentHash.Prefix, StringComparison.Ordinal) ? sha256[ContentHash.Prefix.Length..] : sha256;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long written = 0;
        var failures = 0;
        var mismatches = 0;

        while (true)
        {
            Stream source;
            try
            {
                source = await client.OpenContentAsync(versionId, written, ct).ConfigureAwait(false);
            }
            catch (ProtocolException e) when (e.Status == HttpStatusCode.TooManyRequests)
            {
                busy();
                await DelayAsync(e.RetryAfter ?? retryDelay, ct).ConfigureAwait(false);
                continue;
            }
            catch (ProtocolException e) when (e.Status == HttpStatusCode.NotFound && e.Code == RestoreReasons.VersionNotFound)
            {
                return RestoreReasons.VersionNotFound;
            }
            catch (ProtocolException e) when (e.Status != HttpStatusCode.Unauthorized && !IsTransient(e) && e.Code is not null)
            {
                return e.Code;
            }
            catch (InvalidDataException) when (written > 0 && ++failures <= MaxFailuresWithoutProgress)
            {
                // The content cannot be resumed: from the start.
                Restart();
                continue;
            }
            catch (Exception e) when (IsCut(e, ct) || e is ProtocolException p && IsTransient(p))
            {
                if (++failures > MaxFailuresWithoutProgress)
                    throw e is IOException or OperationCanceledException ? new HttpRequestException("The download failed.", e) : e;
                await DelayAsync((e as ProtocolException)?.RetryAfter ?? retryDelay, ct).ConfigureAwait(false);
                continue;
            }

            var tooLong = false;
            Exception? cut = null;
            await using (source.ConfigureAwait(false))
            {
                while (true)
                {
                    int read;
                    try
                    {
                        read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (IsCut(e, ct) || e is InvalidDataException)
                    {
                        cut = e;
                        break;
                    }

                    if (read == 0)
                        break;
                    if (written + read > size)
                    {
                        tooLong = true;
                        break;
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    failures = 0;
                }
            }

            if (cut is not null)
            {
                if (++failures > MaxFailuresWithoutProgress)
                    throw new HttpRequestException("The download was cut.", cut);
                if (cut is InvalidDataException)
                    Restart();
                await DelayAsync(retryDelay, ct).ConfigureAwait(false);
                continue;
            }

            if (!tooLong && written == size && Convert.ToHexStringLower(hash.GetCurrentHash()) == expected)
            {
                await target.FlushAsync(ct).ConfigureAwait(false);
                return null;
            }

            if (++mismatches > 1)
                return RestoreReasons.HashMismatch;
            Restart();
        }

        void Restart()
        {
            target.SetLength(0);
            target.Position = 0;
            _ = hash.GetHashAndReset();
            written = 0;
        }
    }

    private static bool IsTransient(ProtocolException e) => e.Retryable || (int)e.Status >= 500;

    private static bool IsCut(Exception e, CancellationToken ct) =>
        e is IOException or HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        await Task.Yield();
        await Task.Delay(delay, time, ct).ConfigureAwait(false);
    }
}
