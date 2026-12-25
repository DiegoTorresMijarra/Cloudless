using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

/// <summary>Sends the whole content to the <see cref="FakeBackupServer"/> in one go and checks its hash.</summary>
public sealed class FakeUploader(FakeBackupServer server) : ITusUploader
{
    public readonly List<TusUploadRequest> Requests = [];
    public Func<TusUploadRequest, Task>? Before;
    public Func<IBandwidthLimiter, CancellationToken, Task>? DuringUpload;

    public async Task<TusUploadOutcome> UploadAsync(
        TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter, IProgress<long>? progress, CancellationToken ct)
    {
        lock (Requests)
            Requests.Add(request);
        if (Before is not null)
            await Before(request);
        if (DuringUpload is not null)
            await DuringUpload(limiter, ct);

        await using var content = await source.OpenAsync(0, ct);
        var sent = new MemoryStream();
        await content.CopyToAsync(sent, ct);
        Assert.Equal(request.Size, sent.Length);
        if (request.Sha256 != ContentHash.Prefix + Convert.ToHexStringLower(SHA256.HashData(sent.ToArray())))
        {
            server.Mismatched.TryAdd(request.UploadId, true);
            return new TusUploadOutcome(TusUploadResult.HashMismatch, null);
        }

        server.Done.TryAdd(request.UploadId, true);
        server.Uploaded.Enqueue(request.NodePath);
        return new TusUploadOutcome(TusUploadResult.Created, Guid.NewGuid());
    }
}

/// <summary>One run at a time; every file of its plan is an upload.</summary>
public sealed class FakeBackupServer(Guid jobId) : IBackupProtocolClient
{
    private readonly Dictionary<Guid, (string Source, string Path, long Size, string Sha256, string UploadId)> _entries = [];
    private readonly Dictionary<Guid, ManifestBatchResponse> _accepted = [];
    private readonly Dictionary<Guid, int> _replans = [];
    private Guid? _run;

    public readonly ConcurrentDictionary<string, bool> Done = new();
    public readonly ConcurrentDictionary<string, bool> Mismatched = new();
    public readonly List<CompleteRunRequest> Completes = [];
    public readonly List<CancelRunRequest> Cancels = [];
    public Action? OnClose;
    public bool LoseCompleteResponse;

    /// <summary>Lists the pending uploads with the bare hex, as the servers before the fix did.</summary>
    public bool BareHashes;
    public int Opened;
    public RunState State = RunState.Planning;

    /// <summary>Every manifest batch received, in order.</summary>
    public readonly List<ManifestBatchRequest> Batches = [];

    /// <summary>"source:path" of every upload the server confirmed, over all the runs.</summary>
    public readonly ConcurrentQueue<string> Uploaded = new();

    private RunDto Run(bool resumed) =>
        new(_run!.Value, jobId, State, null, 1, default, _accepted.Count, _entries.Count, resumed);

    public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct)
    {
        var resumed = _run is not null && State is RunState.Planning or RunState.Uploading;
        if (!resumed)
        {
            _run = Guid.NewGuid();
            State = RunState.Planning;
            Opened++;
            _accepted.Clear();
            _entries.Clear();
        }

        return Task.FromResult(Run(resumed));
    }

    public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => Task.FromResult(Run(false));

    public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct)
    {
        if (!_accepted.TryGetValue(batch.BatchId, out var response))
        {
            Batches.Add(batch);
            var results = new List<FileEntryResult>();
            for (var i = 0; i < batch.Entries.Count; i++)
            {
                var entry = batch.Entries[i];
                var id = Guid.NewGuid();
                _entries[id] = (entry.Source, entry.Path, entry.Size, entry.Sha256, $"{id}:0");
                results.Add(new FileEntryResult(i, id, FileEntryResults.Upload, $"{id}:0"));
            }

            response = new ManifestBatchResponse(batch.BatchId, results, []);
            _accepted.Add(batch.BatchId, response);
        }

        return Task.FromResult(response);
    }

    public Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct)
    {
        State = RunState.Uploading;
        OnClose?.Invoke();
        return Task.FromResult<ClosePlanOutcome>(new ClosePlanOutcome.Uploading(_entries.Count, 0, null));
    }

    public async IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        foreach (var (id, e) in _entries.ToList())
        {
            if (Done.ContainsKey(e.UploadId) || Mismatched.ContainsKey(e.UploadId))
                continue;
            var hash = BareHashes ? e.Sha256.Replace(ContentHash.Prefix, "", StringComparison.Ordinal) : e.Sha256;
            yield return new PendingUploadDto(id, e.Source, e.Path, e.Size, hash, e.UploadId);
        }
    }

    public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct)
    {
        var entry = _entries[request.EntryId];
        var attempt = _replans[request.EntryId] = _replans.GetValueOrDefault(request.EntryId) + 1;
        if (attempt >= 3)
            return Task.FromResult(new ReplanResponse("skipped", null, ProtocolErrorCodes.FileChanging));
        var uploadId = $"{request.EntryId}:{attempt}";
        _entries[request.EntryId] = (entry.Source, entry.Path, request.Size, request.Sha256, uploadId);
        return Task.FromResult(new ReplanResponse(FileEntryResults.Upload, uploadId));
    }

    public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct)
    {
        Completes.Add(request);
        State = RunState.Completed;
        if (LoseCompleteResponse)
        {
            LoseCompleteResponse = false;
            throw new HttpRequestException("lost");
        }

        var stats = new RunStats(0, 0, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>(), new Dictionary<string, int>(), 0, 0, 0);
        return Task.FromResult(new RunReport(runId, State, stats, []));
    }

    public Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct)
    {
        Cancels.Add(request);
        State = request.Failed ? RunState.Failed : RunState.Cancelled;
        return Task.CompletedTask;
    }

    public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct) => throw new NotSupportedException();
    public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
    public Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
}
