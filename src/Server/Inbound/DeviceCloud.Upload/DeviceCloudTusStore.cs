using DeviceCloud.Ingest.Application.Tus;
using Microsoft.AspNetCore.Http;
using tusdotnet.Interfaces;

namespace DeviceCloud.Upload;

/// <summary>
/// The tusdotnet store over the use cases of Ingest. It implements creation, termination and expiration only: tusdotnet
/// advertises an extension if and only if the store implements its interface, so concatenation and checksum stay off (ingest.md 6.1).
/// </summary>
internal sealed class DeviceCloudTusStore(ITusUploads uploads, TusRequestContext context, HttpContext http)
    : ITusStore, ITusCreationStore, ITusTerminationStore, ITusExpirationStore
{
    // tusdotnet may ask several things at once (offset, length, expiry) and the use cases share one scoped DbContext: one call at a time.
    private readonly SemaphoreSlim serial = new(1, 1);

    public async Task<string> CreateFileAsync(long uploadLength, string metadata, CancellationToken cancellationToken)
    {
        var outcome = await SerialAsync(() => uploads.CreateResourceAsync(
            new CreateResourceRequest(context.Caller, TusMetadataParser.Parse(metadata), uploadLength), cancellationToken), cancellationToken);
        var created = Unwrap(outcome);
        context.Expires[created.TusId] = created.Expires;
        if (created.Completed) context.CompletedUploadId = created.UploadId;
        return created.TusId;
    }

    public Task<string> GetUploadMetadataAsync(string fileId, CancellationToken cancellationToken) => Task.FromResult("");

    public async Task<long> AppendDataAsync(string fileId, Stream stream, CancellationToken cancellationToken)
    {
        // A PATCH continues at Upload-Offset (tusdotnet already checked it against HEAD); creation-with-upload starts at 0.
        var offset = HttpMethods.IsPatch(http.Request.Method) && long.TryParse(http.Request.Headers["Upload-Offset"].ToString(), out var o) ? o : 0;
        long? declared = http.Request.ContentLength;
        var outcome = await SerialAsync(() => uploads.AppendChunkAsync(new AppendChunkRequest(context.Caller, fileId, offset, stream, declared), cancellationToken), cancellationToken);
        if (HttpMethods.IsPost(http.Request.Method) && outcome.Failure is { Code: TusErrorCodes.PatchTooLarge } tooLarge)
            context.CreationRefusal = tooLarge with { ResourceId = fileId }; // Location: the resource exists and keeps the first MaxPatchBytes
        var chunk = Unwrap(outcome);
        context.Expires[fileId] = chunk.Expires;
        if (chunk.Completed) context.CompletedUploadId = chunk.UploadId;
        return chunk.NewOffset - offset;
    }

    public async Task<bool> FileExistAsync(string fileId, CancellationToken cancellationToken)
    {
        await InfoAsync(fileId, cancellationToken);
        return true;
    }

    public async Task<long?> GetUploadLengthAsync(string fileId, CancellationToken cancellationToken) =>
        (await InfoAsync(fileId, cancellationToken)).Size;

    public async Task<long> GetUploadOffsetAsync(string fileId, CancellationToken cancellationToken) =>
        (await InfoAsync(fileId, cancellationToken)).Offset;

    public async Task DeleteFileAsync(string fileId, CancellationToken cancellationToken) =>
        Unwrap(await SerialAsync(() => uploads.TerminateResourceAsync(context.Caller, fileId, cancellationToken), cancellationToken));

    public Task SetExpirationAsync(string fileId, DateTimeOffset expires, CancellationToken cancellationToken) => Task.CompletedTask; // derived from LastActivityAt

    public async Task<DateTimeOffset?> GetExpirationAsync(string fileId, CancellationToken cancellationToken)
    {
        if (context.Expires.TryGetValue(fileId, out var cached)) return cached;
        return (await InfoAsync(fileId, cancellationToken)).Expires;
    }

    // Expired uploads are swept by the maintenance job of Ingest (issue 0124), not by tusdotnet.
    public Task<IEnumerable<string>> GetExpiredFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IEnumerable<string>>([]);
    public Task<int> RemoveExpiredFilesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    private async Task<ResourceInfo> InfoAsync(string fileId, CancellationToken ct)
    {
        var info = Unwrap(await SerialAsync(() => uploads.GetResourceOffsetAsync(context.Caller, fileId, ct), ct));
        context.Expires[fileId] = info.Expires;
        return info;
    }

    private async Task<T> SerialAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        await serial.WaitAsync(ct);
        try { return await call(); }
        finally { serial.Release(); }
    }

    private static T Unwrap<T>(TusOutcome<T> outcome) =>
        outcome.Failure is { } failure ? throw new TusRequestException(failure) : outcome.Value!;
}
