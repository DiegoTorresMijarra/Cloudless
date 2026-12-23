using DeviceCloud.Audit.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Status;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

/// <summary>GetUploadStatus and RetryFinalize (ingest.md 3.2 and 7.2, issue 0117) against in-memory ports.</summary>
public class UploadStatusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private sealed class MemoryStaging : IUploadStagingStore
    {
        public Dictionary<string, long> Lengths { get; } = [];
        public Task<long> GetLengthAsync(string key, CancellationToken ct) => Lengths.TryGetValue(key, out var l) ? Task.FromResult(l) : throw new StagingNotFoundException(key);
        public Task CreateAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<long> GetAvailableBytesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Repo : IUploadRepository
    {
        public Upload? Current { get; set; }
        public Task<Upload?> GetAsync(UploadId id, CancellationToken ct) => Task.FromResult(Current is { } u && u.Id == id ? u : null);
        public Task<Upload?> LockAsync(UploadId id, CancellationToken ct) => GetAsync(id, ct);
        public Task UpdateAsync(Upload upload, CancellationToken ct) => Task.CompletedTask;
        public Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId? reservation, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
        public Task LockStagingAdmissionAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<OpenUploadCounts> CountOpenByKindAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
        public Task LockUserRegistrationAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountOpenInteractiveAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Upload>> ListByCorrelationAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceUploadUsage> GetUserUsageAsync(UserId user, CancellationToken ct) => throw new NotSupportedException();
        public Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<Upload> ListUnstartedAsync(DateTimeOffset createdBefore, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class PassThrough : IIngestUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    }

    private sealed class ScriptedFinalizer(TusOutcome<FinalizedUpload> outcome) : IUploadFinalizer
    {
        public List<string> Calls { get; } = [];
        public Task<TusOutcome<FinalizedUpload>> FinalizeAsync(string uploadId, TusCaller caller, CancellationToken ct)
        {
            Calls.Add(uploadId);
            return Task.FromResult(outcome);
        }
    }

    private sealed class World
    {
        public Upload Upload { get; }
        public Repo Repository { get; } = new();
        public MemoryStaging Staging { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public FakeClock Clock { get; } = new(T0);
        public TusCaller Owner => new(Upload.DeviceId!.Value.Value, Upload.UserId.Value, "10.0.0.5");
        public TusCaller Stranger { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "10.0.0.9");

        public World(long size = 10, bool waiting = false)
        {
            Upload = Upload.Register(new NewUpload(UploadId.New(), new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()), new CorrelationId(Guid.NewGuid()),
                "g1", new NodeId(Guid.NewGuid()), "DCIM", "c.jpg", "DCIM/c.jpg", new string('a', 64), size, T0, waiting ? null : new QuotaReservationId(Guid.NewGuid()), size, !waiting, T0));
            Repository.Current = Upload;
        }

        public World Receiving(long offset) { Upload.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0); Upload.RecordProgress(offset, T0); return this; }
        public World Received() => Receiving(Upload.Size);
        public FinalizeToken Claim() { var t = FinalizeToken.New(); Upload.ClaimFinalization(t, T0, Lease); return t; }
        public GetUploadStatus Status() => new(Repository, new PassThrough(), Audit, Clock);
        public RetryFinalize Retry(IUploadFinalizer finalizer) => new(Repository, new PassThrough(), finalizer, Staging, Audit, Clock);
        public Task<TusOutcome<UploadStatusView>> GetAsync() => Status().GetAsync(Owner, Upload.Id.Value, CancellationToken.None);
    }

    private static UploadStatusView Ok(TusOutcome<UploadStatusView> o)
    {
        Assert.Null(o.Failure);
        Assert.NotNull(o.Value);
        return o.Value;
    }

    [Fact]
    public async Task A_committed_upload_reports_its_result_and_the_Version()
    {
        var w = new World().Received();
        var version = Guid.NewGuid();
        var node = Guid.NewGuid();
        w.Upload.Commit(w.Claim(), UploadResult.Created, version, new NodeId(node), T0, true);

        var view = Ok(await w.GetAsync());

        Assert.Equal(("committed", "created", version, node, 10L, 10L), (view.State, view.Result, view.VersionId, view.NodeId, view.Offset, view.Size));
        Assert.Null(view.Error);
        Assert.Equal(w.Upload.Id.Value, view.UploadId);
    }

    [Fact]
    public async Task A_receiving_upload_reports_the_offset_received_so_far()
    {
        var w = new World().Receiving(5);
        var view = Ok(await w.GetAsync());
        Assert.Equal(("receiving", 5L, 10L), (view.State, view.Offset, view.Size));
        Assert.Null(view.Result);
        Assert.Null(view.VersionId);
        Assert.Null(view.Error);
    }

    [Theory]
    [InlineData("waiting")]
    [InlineData("ready")]
    [InlineData("received")]
    [InlineData("finalizing")]
    public async Task Non_terminal_states_use_their_snake_case_name_without_error(string state)
    {
        var w = new World(waiting: state == "waiting");
        if (state == "received") w.Received();
        if (state == "finalizing") { w.Received(); w.Claim(); }
        var view = Ok(await w.GetAsync());
        Assert.Equal(state, view.State);
        Assert.Null(view.Error);
    }

    [Fact]
    public async Task A_pending_retry_upload_reports_a_retryable_error()
    {
        var w = new World().Received();
        w.Upload.MarkPendingRetry(w.Claim(), UploadFailureCodes.BlobUnavailable, T0);
        var view = Ok(await w.GetAsync());
        Assert.Equal("pending_retry", view.State);
        Assert.Equal(new UploadErrorView("blob_unavailable", true), view.Error);
    }

    [Fact]
    public async Task A_failed_upload_reports_a_final_error()
    {
        var w = new World().Received();
        w.Upload.Fail(w.Claim(), UploadFailureCodes.QuotaExceeded, T0);
        var view = Ok(await w.GetAsync());
        Assert.Equal("failed", view.State);
        Assert.Equal(new UploadErrorView("quota_exceeded", false), view.Error);
    }

    [Fact]
    public async Task A_hash_mismatch_upload_reports_hash_mismatch_as_final()
    {
        var w = new World().Received();
        w.Upload.MarkHashMismatch(w.Claim(), T0);
        var view = Ok(await w.GetAsync());
        Assert.Equal("hash_mismatch", view.State);
        Assert.Equal(new UploadErrorView("hash_mismatch", false), view.Error);
    }

    [Fact]
    public async Task A_cancelled_upload_reports_its_reason()
    {
        var w = new World().Receiving(3);
        w.Upload.Cancel(CancelReasons.GrantExpired, T0);
        var view = Ok(await w.GetAsync());
        Assert.Equal("cancelled", view.State);
        Assert.Equal(new UploadErrorView("grant_expired", false), view.Error);
    }

    [Fact]
    public async Task An_unknown_upload_is_not_found_without_audit()
    {
        var w = new World();
        var outcome = await w.Status().GetAsync(w.Owner, UploadId.New().Value, CancellationToken.None);
        Assert.Equal(new TusFailure("upload_not_found", 404), outcome.Failure);
        Assert.Empty(w.Audit.Records);
    }

    [Fact]
    public async Task Another_Device_gets_not_found_and_the_denial_is_audited()
    {
        var w = new World().Received();
        var outcome = await w.Status().GetAsync(w.Stranger, w.Upload.Id.Value, CancellationToken.None);

        Assert.Equal(new TusFailure("upload_not_found", 404), outcome.Failure);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal((IngestAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal(AuditPrincipal.Device(w.Stranger.DeviceId!.Value, w.Stranger.UserId), record.Principal);
        Assert.Equal("upload_not_owned", record.Details!["reason"]);
        Assert.Equal(w.Upload.Id.Value, record.Details["uploadId"]);
    }

    [Fact]
    public async Task Retrying_delegates_to_the_finalizer_and_returns_its_outcome()
    {
        var w = new World().Received();
        var version = Guid.NewGuid();
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload("created", version, Guid.NewGuid())));

        var outcome = await w.Retry(finalizer).RetryAsync(w.Owner, w.Upload.Id.Value, CancellationToken.None);

        Assert.Equal(w.Upload.Id.Value, Assert.Single(finalizer.Calls));
        Assert.NotNull(outcome.Value);
        Assert.Equal(("created", version), (outcome.Value.Result, outcome.Value.VersionId));
    }

    [Fact]
    public async Task Retrying_a_Receiving_upload_whose_staging_is_complete_registers_the_progress_before_finalizing()
    {
        var w = new World(10).Receiving(4);
        w.Staging.Lengths[w.Upload.StagingKey!.Value.Value] = 10;
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload("created", Guid.NewGuid(), Guid.NewGuid())));

        await w.Retry(finalizer).RetryAsync(w.Owner, w.Upload.Id.Value, CancellationToken.None);

        Assert.Equal(UploadState.Received, w.Upload.State);
        Assert.Equal(10, w.Upload.Offset);
    }

    [Fact]
    public async Task Retrying_a_Receiving_upload_with_an_incomplete_staging_leaves_it_Receiving()
    {
        var w = new World(10).Receiving(4);
        w.Staging.Lengths[w.Upload.StagingKey!.Value.Value] = 7;
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Fail(new TusFailure("upload_not_received", 409)));

        await w.Retry(finalizer).RetryAsync(w.Owner, w.Upload.Id.Value, CancellationToken.None);

        Assert.Equal(UploadState.Receiving, w.Upload.State);
        Assert.Equal(4, w.Upload.Offset);
    }

    [Fact]
    public async Task Retrying_returns_the_failure_of_the_finalizer_as_it_is()
    {
        var w = new World().Receiving(5);
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Fail(new TusFailure("upload_not_received", 409)));
        var outcome = await w.Retry(finalizer).RetryAsync(w.Owner, w.Upload.Id.Value, CancellationToken.None);
        Assert.Equal(new TusFailure("upload_not_received", 409), outcome.Failure);
    }

    [Fact]
    public async Task Retrying_an_upload_of_another_Device_is_not_found_audited_and_never_finalizes()
    {
        var w = new World().Received();
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload("created", null, null)));

        var outcome = await w.Retry(finalizer).RetryAsync(w.Stranger, w.Upload.Id.Value, CancellationToken.None);

        Assert.Equal(new TusFailure("upload_not_found", 404), outcome.Failure);
        Assert.Empty(finalizer.Calls);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal((IngestAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal("upload_not_owned", record.Details!["reason"]);
    }

    [Fact]
    public async Task Retrying_an_unknown_upload_is_not_found_without_audit()
    {
        var w = new World();
        var finalizer = new ScriptedFinalizer(TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload("created", null, null)));
        var outcome = await w.Retry(finalizer).RetryAsync(w.Owner, UploadId.New().Value, CancellationToken.None);
        Assert.Equal(new TusFailure("upload_not_found", 404), outcome.Failure);
        Assert.Empty(finalizer.Calls);
        Assert.Empty(w.Audit.Records);
    }
}
