using System.Net;
using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Amazon.S3.Transfer;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;
using ByteRange = DeviceCloud.Storage.Application.ByteRange;

namespace DeviceCloud.Adapters.BlobStore.S3;

/// <summary>
/// <see cref="IBlobStore"/> over any S3-compatible engine (path-style), with profiles for SeaweedFS and RustFS (ADR-0005).
/// Skeleton of the spike S1: retries, multipart tuning and observability arrive in E2.
/// </summary>
public sealed class S3BlobStore : IBlobStore, IDisposable
{
    private const string Prefix = "blobs/";

    /// <summary>Up to this size a Blob is buffered and sent with a single PutObject; larger ones go through multipart upload.</summary>
    private const long SingleRequestLimit = 8L * 1024 * 1024;

    private const long PartSize = 16L * 1024 * 1024;

    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly int _listPageSize;
    private volatile bool _containerVerified;

    public S3BlobStore(S3BlobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _bucket = options.Bucket;
        _listPageSize = options.ListPageSize;
        _s3 = new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), ConfigFor(options));
    }

    /// <summary>Engine-specific client settings. Today both profiles share them; the switch is where a difference found by the spike goes.</summary>
    internal static AmazonS3Config ConfigFor(S3BlobStoreOptions options)
    {
        var config = new AmazonS3Config
        {
            ServiceURL = options.Endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = options.Region,
            // Third-party engines do not implement the default CRC checksums of the AWS SDK for every request type.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            MaxErrorRetry = 2,
        };

        return options.RequiredProfile switch
        {
            S3EngineProfile.SeaweedFs => config,
            S3EngineProfile.RustFs => config,
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.RequiredProfile, "Unknown S3 engine profile."),
        };
    }

    /// <summary>Creates the S3 container if it does not exist. Used by fixtures and by the first start; not part of the port.</summary>
    public async Task EnsureBucketAsync(CancellationToken ct)
    {
        var buckets = await _s3.ListBucketsAsync(ct);
        if (buckets.Buckets?.Any(b => b.BucketName == _bucket) == true)
        {
            _containerVerified = true;
            return;
        }

        try
        {
            await _s3.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, ct);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // Lost a race with another creator of the same container: it exists, which is what was wanted.
        }

        _containerVerified = true;
    }

    public async Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct)
    {
        try
        {
            await _s3.GetObjectMetadataAsync(_bucket, hash.ToObjectKey(), ct);
            return true;
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket")
        {
            throw MissingContainer();
        }
        catch (AmazonS3Exception e) when (IsNotFound(e))
        {
            // HEAD has no body: a 404 is the same for a missing key and for a missing container. Tell them apart once.
            if (!_containerVerified && !await AmazonS3Util.DoesS3BucketExistV2Async(_s3, _bucket))
                throw MissingContainer();
            _containerVerified = true;
            return false;
        }
    }

    private BlobStoreConfigurationException MissingContainer() =>
        new($"The S3 container '{_bucket}' does not exist or is not reachable with the configured endpoint and credentials (S3.Bucket).");

    public async Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (await ExistsAsync(hash, ct))
            return;

        var key = hash.ToObjectKey();
        if (size <= SingleRequestLimit)
        {
            var buffer = new MemoryStream(checked((int)size));
            await CopyExactlyAsync(content, buffer, size, ct);
            buffer.Position = 0;
            await _s3.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = key, InputStream = buffer }, ct);
            return;
        }

        using var transfer = new TransferUtility(_s3);
        await transfer.UploadAsync(
            new TransferUtilityUploadRequest
            {
                BucketName = _bucket,
                Key = key,
                InputStream = new ExactLengthStream(content, size),
                PartSize = PartSize,
                AutoCloseStream = false,
            },
            ct);
    }

    public async Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
    {
        var request = new GetObjectRequest { BucketName = _bucket, Key = hash.ToObjectKey() };
        if (range is { } r)
        {
            // Saturating end: Offset + Length overflows for Length = long.MaxValue. Then the range is open-ended.
            request.ByteRange = r.Length > long.MaxValue - r.Offset
                ? new Amazon.S3.Model.ByteRange($"bytes={r.Offset}-")
                : new Amazon.S3.Model.ByteRange(r.Offset, r.Offset + r.Length - 1);
        }

        try
        {
            return new ResponseOwningStream(await _s3.GetObjectAsync(request, ct));
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchKey")
        {
            throw new BlobNotFoundException(hash);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket")
        {
            throw MissingContainer();
        }
        catch (AmazonS3Exception e) when (range is not null && (e.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable || e.ErrorCode == "InvalidRange"))
        {
            // The offset is at or past the end of the Blob (or the Blob has no bytes): the contract says an empty stream.
            return Stream.Null;
        }
    }

    public Task DeleteAsync(BlobHash hash, CancellationToken ct) =>
        _s3.DeleteObjectAsync(_bucket, hash.ToObjectKey(), ct); // S3 answers 204 for a missing key: idempotent by protocol.

    public async IAsyncEnumerable<BlobHash> ListAsync([EnumeratorCancellation] CancellationToken ct)
    {
        string? token = null;
        do
        {
            var page = await _s3.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = _bucket, Prefix = Prefix, ContinuationToken = token, MaxKeys = _listPageSize }, ct);
            foreach (var item in page.S3Objects ?? [])
            {
                var name = item.Key[(item.Key.LastIndexOf('/') + 1)..];
                if (BlobHash.TryParse(name, out var hash))
                    yield return hash;
            }

            if (page.IsTruncated == true)
                token = page.NextContinuationToken
                    ?? throw new InvalidOperationException("The engine reported a truncated listing without a continuation token.");
            else
                token = null;
        }
        while (token is not null);
    }

    public void Dispose() => _s3.Dispose();

    private static bool IsNotFound(AmazonS3Exception e) =>
        e.StatusCode == HttpStatusCode.NotFound || e.ErrorCode is "NoSuchKey" or "NotFound";

    private static async Task CopyExactlyAsync(Stream source, Stream target, long size, CancellationToken ct)
    {
        var buffer = new byte[81920];
        var remaining = size;
        while (remaining > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
            if (read == 0)
                throw new InvalidDataException($"The content ended {remaining} bytes before the declared size of {size}.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            remaining -= read;
        }
    }
}
