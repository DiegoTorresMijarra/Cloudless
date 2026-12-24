using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client;

/// <summary>A conditional read: <see cref="Value"/> is null when the server answered <c>304</c>.</summary>
public sealed record ConditionalResult<T>(bool NotModified, T? Value, string? ETag) where T : class;

/// <summary>What closing the plan of a Run led to (protocolo-backup.md 4.6).</summary>
public abstract record ClosePlanOutcome
{
    private ClosePlanOutcome()
    {
    }

    /// <summary>The server is still linking: repeat the same request in a few seconds.</summary>
    public sealed record Linking(int Linked, int Remaining) : ClosePlanOutcome;

    public sealed record Uploading(int PendingUploads, int ConvertedToUpload, DeletionSummary? Deletions) : ClosePlanOutcome;

    public sealed record QuotaExceeded(IReadOnlyList<QuotaShortfall> Scopes) : ClosePlanOutcome;

    /// <summary>The server does not hold everything the client says it sent.</summary>
    public sealed record Incomplete(ClosePlanRequest Expected, ClosePlanRequest Received) : ClosePlanOutcome;
}

/// <summary>The calls of the backup protocol (cliente-dotnet.md 2). Error responses are <see cref="ProtocolException"/>.</summary>
public interface IBackupProtocolClient
{
    Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct);

    Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct);

    Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct);

    Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct);

    Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct);

    Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct);

    IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, CancellationToken ct);

    Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct);

    Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct);

    Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct);

    Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct);

    Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct);
}

public sealed class BackupProtocolClient(DeviceCloudChannel channel) : IBackupProtocolClient
{
    private readonly DeviceCloudChannel _channel = channel;

    public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => Task.FromResult<ProtocolInfo>(null!);

    public Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct) =>
        Task.FromResult(new ConditionalResult<DeviceJobsResponse>(false, null, null));

    public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct) => Task.FromResult<RunDto>(null!);

    public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => Task.FromResult<RunDto>(null!);

    public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct) =>
        Task.FromResult<ManifestBatchResponse>(null!);

    public Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct) =>
        Task.FromResult<ClosePlanOutcome>(null!);

    public async IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct) => Task.FromResult<ReplanResponse>(null!);

    public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct) => Task.FromResult<RunReport>(null!);

    public Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct) => Task.CompletedTask;

    public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => Task.FromResult<UploadStatusDto>(null!);

    public Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct) => Task.FromResult<UploadStatusDto>(null!);
}
