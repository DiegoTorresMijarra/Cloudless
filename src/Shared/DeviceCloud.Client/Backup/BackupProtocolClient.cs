using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeviceCloud.Client.Http;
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
    private const string Backup = "api/backup/";

    private readonly HttpClient _http = channel.Http;

    public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => _http.GetAsync<ProtocolInfo>(Backup + "protocol", ct);

    public async Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Backup + "device/jobs");
        if (etag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NotModified
            ? new(true, null, response.ETag() ?? etag)
            : new(false, await response.ReadAsync<DeviceJobsResponse>(ct).ConfigureAwait(false), response.ETag());
    }

    public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct) => _http.PostAsync<RunDto>(Backup + "runs", request, ct);

    public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => _http.GetAsync<RunDto>(Run(runId), ct);

    public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct) =>
        _http.PostAsync<ManifestBatchResponse>(Run(runId) + "/manifest", batch, ct);

    public async Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct)
    {
        try
        {
            var closed = await _http.PostAsync<ClosePlanResponse>(Run(runId) + "/plan/close", request, ct).ConfigureAwait(false);
            return closed.Phase switch
            {
                "linking" => new ClosePlanOutcome.Linking(closed.Linked ?? 0, closed.Remaining ?? 0),
                "uploading" => new ClosePlanOutcome.Uploading(closed.PendingUploads ?? 0, closed.ConvertedToUpload ?? 0, closed.Deletions),
                _ => throw new InvalidDataException("The server answered an unknown plan phase."),
            };
        }
        catch (ProtocolException e) when (e is { Code: ProtocolErrorCodes.QuotaExceeded, Problem: { } problem })
        {
            return new ClosePlanOutcome.QuotaExceeded(Member<IReadOnlyList<QuotaShortfall>>(problem, "scopes"));
        }
        catch (ProtocolException e) when (e is { Code: ProtocolErrorCodes.PlanIncomplete, Problem: { } problem })
        {
            return new ClosePlanOutcome.Incomplete(Member<ClosePlanRequest>(problem, "expected"), Member<ClosePlanRequest>(problem, "received"));
        }
    }

    public async IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, [EnumeratorCancellation] CancellationToken ct)
    {
        string? cursor = null;
        do
        {
            var query = cursor is null ? "" : "?cursor=" + Uri.EscapeDataString(cursor);
            var page = await _http.GetAsync<PendingUploadsResponse>(Run(runId) + "/uploads" + query, ct).ConfigureAwait(false);
            foreach (var item in page.Items)
                yield return item;
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct) =>
        _http.PostAsync<ReplanResponse>(Run(runId) + "/replans", request, ct);

    public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct) =>
        _http.PostAsync<RunReport>(Run(runId) + "/complete", request, ct);

    public async Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct)
    {
        using var content = ProtocolHttp.Body(request);
        using var response = await _http.PostAsync(Run(runId) + "/cancel", content, ct).ConfigureAwait(false);
    }

    public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => _http.GetAsync<UploadStatusDto>(Upload(uploadId), ct);

    public async Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct)
    {
        using (await _http.PostAsync(Upload(uploadId) + "/finalize", content: null, ct).ConfigureAwait(false))
        {
        }

        // The answer of finalize is partial (200 result or 202 state): the status has all of it.
        return await GetUploadAsync(uploadId, ct).ConfigureAwait(false);
    }

    private static string Run(Guid runId) => $"{Backup}runs/{runId}";

    private static string Upload(string uploadId) => "api/uploads/" + Uri.EscapeDataString(uploadId);

    private static T Member<T>(JsonElement problem, string name) =>
        problem.TryGetProperty(name, out var value) && value.Deserialize<T>(ProtocolJson.Options) is { } member
            ? member
            : throw new InvalidDataException($"The problem of the server has no '{name}'.");
}
