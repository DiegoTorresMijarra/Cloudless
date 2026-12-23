using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

/// <summary>Finalization of a received upload (ingest.md 6.4, issue 0116) against fakes of every outbound port.</summary>
public partial class UploadFinalizerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class MemoryUploads : IUploadRepository
    {
        public Upload? Current { get; set; }
        public List<UploadState> Updates { get; } = [];
        public SemaphoreSlim Updated { get; } = new(0);
        public Task<Upload?> GetAsync(UploadId id, CancellationToken ct) => Task.FromResult(Current is { } u && u.Id == id ? u : null);
        public Task<Upload?> LockAsync(UploadId id, CancellationToken ct) => GetAsync(id, ct);
        public Task UpdateAsync(Upload upload, CancellationToken ct)
        {
            lock (Updates) Updates.Add(upload.State);
            Updated.Release();
            return Task.CompletedTask;
        }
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

    private sealed class MemoryStaging : IUploadStagingStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public Task CreateAsync(string key, CancellationToken ct) { Files.TryAdd(key, []); return Task.CompletedTask; }
        public Task<long> GetLengthAsync(string key, CancellationToken ct) =>
            Files.TryGetValue(key, out var b) ? Task.FromResult((long)b.Length) : throw new StagingNotFoundException(key);
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) =>
            Files.TryGetValue(key, out var b) ? Task.FromResult<Stream>(new MemoryStream(b, false)) : throw new StagingNotFoundException(key);
        public Task DeleteAsync(string key, CancellationToken ct) { Files.Remove(key); return Task.CompletedTask; }
        public Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<long> GetAvailableBytesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Settings(IngestSettingsSnapshot snapshot) : IIngestSettings
    {
        public IngestSettingsSnapshot Current { get; } = snapshot;
    }

    private sealed class Events : IIngestEventPublisher
    {
        public List<IIngestEvent> Published { get; } = [];
        public Task PublishAsync(IIngestEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class World
    {
        public byte[] Payload { get; }
        public string Hash { get; }
        public Upload Upload { get; }
        public FakeClock Clock { get; }
        public MemoryUploads Repository { get; } = new();
        public MemoryStaging Staging { get; } = new();
        public Events Published { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public Fake<IStorageIngestion> StorageFake { get; }
        public IStorageIngestion Storage { get; }
        public Fake<IIdentityQueries> IdentityFake { get; }
        public IIdentityQueries Identity { get; }
        public ReservationExtensionTracker Tracker { get; } = new();
        public IngestSettingsSnapshot Snapshot { get; set; } = new() { StoreRetryBaseDelay = TimeSpan.FromMilliseconds(1) };
        public Guid FolderId { get; } = Guid.NewGuid();
        public Guid ReservationId { get; }
        public List<BlobStoreResult> StoreScript { get; } = [];
        public int StoreCalls { get; private set; }
        public List<(CurrentPrincipal Principal, CommitVersionRequest Request)> Commits { get; } = [];
        public List<(Guid Id, DateTimeOffset ExpiresAt)> Extensions { get; } = [];
        public List<(CurrentPrincipal Principal, Guid Base, string Path)> Folders { get; } = [];
        public Func<CommitVersionResult> Commit { get; set; } = () => new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true);
        public Func<FolderResult> Folder { get; set; }
        public Action? OnStore { get; set; }
        public IdentityDeviceStatus? DeviceStatus { get; set; } = IdentityDeviceStatus.Active;
        public CommitVersionResult.Created? Committed { get; set; }

        public World(byte[]? payload = null, long? declaredSize = null, string? declaredHash = null, bool withReservation = true,
            CorrelationId? correlation = null, Guid? reservationId = null, FakeClock? clock = null,
            InteractiveNamePolicy? interactive = null, bool clientHash = true)
        {
            Clock = clock ?? new FakeClock(T0);
            ReservationId = reservationId ?? Guid.NewGuid();
            Payload = payload ?? "hello finalization"u8.ToArray();
            Hash = Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();
            Folder = () => new FolderResult.Ok(FolderId);
            var size = declaredSize ?? Payload.Length;
            var reservation = withReservation && size > 0 ? new QuotaReservationId(ReservationId) : (QuotaReservationId?)null;
            Upload = interactive is { } policy
                ? Upload.RegisterInteractive(new NewInteractiveUpload(UploadId.New(), new UserId(Guid.NewGuid()), new CorrelationId(Guid.NewGuid()), "g1",
                    new NodeId(Guid.NewGuid()), new InteractiveItem("g1", "DCIM/2026", "c.jpg", "DCIM/2026/c.jpg", size, T0, policy,
                        declaredHash ?? (clientHash ? Hash : null)), T0))
                : Upload.Register(new NewUpload(UploadId.New(), new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()), correlation ?? new CorrelationId(Guid.NewGuid()),
                "g1", new NodeId(Guid.NewGuid()), "DCIM/2026", "c.jpg", "DCIM/2026/c.jpg", declaredHash ?? Hash, size, T0, reservation,
                reservation is null ? 0 : size, true, T0));
            Upload.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0);
            Staging.Files[Upload.StagingKey!.Value.Value] = Payload;
            Upload.RecordProgress(Math.Min(size, Payload.Length), T0);
            if (Upload.State != UploadState.Received) Upload.RecordProgress(size, T0);
            Repository.Current = Upload;

            (Storage, StorageFake) = Fake<IStorageIngestion>.Create();
            StorageFake.Members[nameof(IStorageIngestion.StoreBlobAsync)] = a =>
            {
                var call = StoreCalls++;
                OnStore?.Invoke();
                return StoreScript.Count > call ? StoreScript[call] : StoreScript.Count > 0 ? StoreScript[^1] : BlobStoreResult.Stored;
            };
            StorageFake.Members[nameof(IStorageIngestion.FindCommittedVersionAsync)] = a => Committed;
            StorageFake.Members[nameof(IStorageIngestion.EnsureFolderPathAsync)] = a => { Folders.Add(((CurrentPrincipal)a[0]!, (Guid)a[1]!, (string)a[2]!)); return Folder(); };
            StorageFake.Members[nameof(IStorageIngestion.CommitVersionAsync)] = a => { Commits.Add(((CurrentPrincipal)a[0]!, (CommitVersionRequest)a[1]!)); return Commit(); };
            StorageFake.Members[nameof(IStorageIngestion.ExtendQuotaReservationAsync)] = a => { Extensions.Add(((Guid)a[0]!, (DateTimeOffset)a[1]!)); return QuotaReservationExtendResult.Extended; };

            (Identity, IdentityFake) = Fake<IIdentityQueries>.Create();
            IdentityFake.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
                DeviceStatus is { } s ? new IdentityDeviceSummary((Guid)a[0]!, Upload.UserId.Value, "phone", IdentityDevicePlatform.Android, s) : null;
        }

        public UploadFinalizer Finalizer() => new(Repository, new PassThrough(), Staging, new Settings(Snapshot), Storage, Identity, Published, Audit, Tracker, Clock);
        public TusCaller Caller => new(Upload.DeviceId?.Value, Upload.UserId.Value, "10.0.0.5");
        public Task<TusOutcome<FinalizedUpload>> RunAsync() => Finalizer().FinalizeAsync(Upload.Id.Value, Caller, CancellationToken.None);
        public bool StagingExists => Staging.Files.ContainsKey(Upload.StagingKey!.Value.Value);
    }

    private static void AssertFailure(TusOutcome<FinalizedUpload> outcome, string code, int status)
    {
        Assert.NotNull(outcome.Failure);
        Assert.Equal(code, outcome.Failure!.Code);
        Assert.Equal(status, outcome.Failure.Status);
    }

    [Fact]
    public async Task A_complete_upload_creates_the_Version_and_deletes_the_staging_file()
    {
        var w = new World();
        var outcome = await w.RunAsync();

        Assert.Null(outcome.Failure);
        Assert.Equal("created", outcome.Value!.Result);
        Assert.Equal(UploadState.Committed, w.Upload.State);
        Assert.Equal(UploadResult.Created, w.Upload.Result);
        Assert.False(w.StagingExists);
        var (principal, request) = Assert.Single(w.Commits);
        Assert.Equal(PrincipalType.Device, principal.Type);
        Assert.Equal(w.Upload.DeviceId!.Value.Value, principal.PrincipalId);
        Assert.Equal(w.Upload.UserId.Value, principal.UserId);
        Assert.Equal(new CommitVersionRequest(w.FolderId, "c.jpg", w.Hash, w.Payload.Length, T0, w.Upload.DeviceId!.Value.Value, w.ReservationId, w.Payload.Length, IdempotencyKey: w.Upload.Id.Value), request);
        var folder = Assert.Single(w.Folders);
        Assert.Equal((w.Upload.BaseNodeId.Value, "DCIM/2026"), (folder.Base, folder.Path));
        var committed = Assert.IsType<UploadCommitted>(Assert.Single(w.Published.Published));
        Assert.Equal((w.Upload.Id.Value, "g1", "created"), (committed.UploadId, committed.GrantKey, committed.Result));
    }

    [Fact]
    public async Task A_Version_already_committed_with_this_upload_is_recorded_without_storing_or_committing_again()
    {
        var replayed = new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true, "c.jpg");
        var w = new World { Committed = replayed, DeviceStatus = IdentityDeviceStatus.Revoked };
        var outcome = await w.RunAsync();

        Assert.Equal("created", outcome.Value!.Result);
        Assert.Equal((UploadState.Committed, UploadResult.Created), (w.Upload.State, w.Upload.Result));
        Assert.Equal(0, w.StoreCalls);
        Assert.Empty(w.Folders);
        Assert.Empty(w.Commits);
        Assert.False(w.StagingExists);
    }

    [Theory]
    [InlineData("unchanged", UploadResult.Unchanged)]
    [InlineData("superseded", UploadResult.Superseded)]
    public async Task Unchanged_and_superseded_commits_are_committed_uploads(string wire, UploadResult expected)
    {
        var w = new World { Commit = () => wire == "unchanged" ? new CommitVersionResult.Unchanged() : new CommitVersionResult.Superseded() };
        var outcome = await w.RunAsync();

        Assert.Equal(wire, outcome.Value!.Result);
        Assert.Equal(expected, w.Upload.Result);
        Assert.Equal(UploadState.Committed, w.Upload.State);
    }

    [Fact]
    public async Task An_empty_file_is_finalized_with_the_hash_of_zero_bytes()
    {
        var w = new World(payload: [], withReservation: false);
        var outcome = await w.RunAsync();

        Assert.Equal("created", outcome.Value!.Result);
        Assert.Equal(UploadState.Committed, w.Upload.State);
        Assert.Equal(0, Assert.Single(w.Commits).Request.Size);
        Assert.Null(w.Commits[0].Request.QuotaReservationId);
    }

    [Fact]
    public async Task A_hash_that_differs_is_a_hash_mismatch_and_the_staging_file_is_discarded()
    {
        var w = new World(declaredHash: new string('b', 64));
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "hash_mismatch", 460);
        Assert.Equal(UploadState.HashMismatch, w.Upload.State);
        Assert.False(w.StagingExists);
        Assert.Equal(0, w.StoreCalls);
        var failed = Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published));
        Assert.Equal("hash_mismatch", failed.Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(IngestAuditActions.HashMismatch, record.Action);
        Assert.Equal(AuditOutcome.Failed, record.Outcome);
    }

    [Fact]
    public async Task A_staging_file_of_another_length_fails_with_size_mismatch()
    {
        var w = new World(declaredSize: 5);
        w.Staging.Files[w.Upload.StagingKey!.Value.Value] = w.Payload; // 18 bytes, the grant says 5
        var outcome = await w.RunAsync();

        Assert.NotNull(outcome.Failure);
        Assert.Equal(UploadState.Failed, w.Upload.State);
        Assert.Equal(UploadFailureCodes.SizeMismatch, w.Upload.FailureCode);
        Assert.Equal(0, w.StoreCalls);
        Assert.Equal("size_mismatch", Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published)).Code);
        Assert.Equal(IngestAuditActions.Failed, Assert.Single(w.Audit.Records).Action);
    }

    [Fact]
    public async Task A_Blob_store_that_reports_hash_mismatch_is_handled_like_a_recalculation_that_differs()
    {
        var w = new World();
        w.StoreScript.Add(BlobStoreResult.HashMismatch);
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "hash_mismatch", 460);
        Assert.Equal(UploadState.HashMismatch, w.Upload.State);
        Assert.False(w.StagingExists);
        Assert.Empty(w.Commits);
    }

    [Theory]
    [InlineData(BlobStoreResult.Unavailable, "blob_unavailable")]
    [InlineData(BlobStoreResult.Busy, "storage_busy")]
    public async Task A_Blob_that_stays_unavailable_after_the_retries_leaves_the_upload_PendingRetry(BlobStoreResult result, string code)
    {
        var w = new World();
        w.StoreScript.Add(result);
        var outcome = await w.RunAsync();

        AssertFailure(outcome, code, 503);
        Assert.NotNull(outcome.Failure!.RetryAfterSeconds);
        Assert.Equal(4, w.StoreCalls); // the first attempt and StoreRetryAttempts (3) retries
        Assert.Equal(UploadState.PendingRetry, w.Upload.State);
        Assert.Equal(code, w.Upload.FailureCode);
        Assert.True(w.StagingExists);
        Assert.Empty(w.Commits);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_Blob_that_becomes_available_during_the_retries_commits()
    {
        var w = new World();
        w.StoreScript.AddRange([BlobStoreResult.Unavailable, BlobStoreResult.Busy, BlobStoreResult.AlreadyPresent]);
        var outcome = await w.RunAsync();

        Assert.Equal("created", outcome.Value!.Result);
        Assert.Equal(3, w.StoreCalls);
    }

    [Fact]
    public async Task A_cancellation_requested_during_the_finalization_wins_before_the_commit()
    {
        var w = new World();
        w.OnStore = () => Assert.Equal(CancelOutcome.CancelRequested, w.Upload.Cancel("backup_cancelled", T0));
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "upload_gone", 410);
        Assert.Equal(UploadState.Cancelled, w.Upload.State);
        Assert.Empty(w.Commits);
        Assert.Empty(w.Folders);
        Assert.False(w.StagingExists);
    }

    [Theory]
    [InlineData(IdentityDeviceStatus.Revoked)]
    [InlineData(IdentityDeviceStatus.RelinkRequired)]
    [InlineData(null)]
    public async Task A_Device_that_is_not_active_cancels_the_upload_before_the_commit(IdentityDeviceStatus? status)
    {
        var w = new World { DeviceStatus = status };
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "upload_gone", 410);
        Assert.Equal(UploadState.Cancelled, w.Upload.State);
        Assert.Equal(CancelReasons.DeviceNotActive, w.Upload.CancelReason);
        Assert.Empty(w.Commits);
        Assert.False(w.StagingExists);
        var failed = Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published));
        Assert.Equal("device_not_active", failed.Code);
    }

    [Fact]
    public async Task A_Device_revoked_after_the_hash_is_noticed_before_the_commit()
    {
        var w = new World();
        w.OnStore = () => w.DeviceStatus = IdentityDeviceStatus.Revoked;
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "upload_gone", 410);
        Assert.Equal(UploadState.Cancelled, w.Upload.State);
        Assert.Empty(w.Commits);
    }

    public static TheoryData<string, int, string> CommitFailures => new()
    {
        { "quota", 507, "quota_exceeded" },
        { "conflict", 409, "name_conflict" },
        { "trash", 409, "node_in_trash" },
        { "denied", 403, "denied" },
        { "invalid", 0, "invalid_name" },
    };

    [Theory]
    [MemberData(nameof(CommitFailures))]
    public async Task A_Version_that_cannot_be_committed_fails_the_upload_with_the_code(string kind, int status, string stored)
    {
        var w = new World
        {
            Commit = () => kind switch
            {
                "quota" => new CommitVersionResult.QuotaExceeded("space"),
                "conflict" => new CommitVersionResult.NameConflict(),
                "trash" => new CommitVersionResult.NodeInTrash(),
                "denied" => new CommitVersionResult.Denied(),
                _ => new CommitVersionResult.Invalid("invalid_name"),
            },
        };
        var outcome = await w.RunAsync();

        Assert.NotNull(outcome.Failure);
        if (status != 0) Assert.Equal(status, outcome.Failure!.Status);
        Assert.Equal(UploadState.Failed, w.Upload.State);
        Assert.Equal(stored, w.Upload.FailureCode);
        Assert.False(w.StagingExists);
        Assert.Equal(stored, Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published)).Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(IngestAuditActions.Failed, record.Action);
        Assert.Equal(stored, record.Details["failure"]);
    }

    [Fact]
    public async Task A_denied_commit_answers_403_node_action_denied()
    {
        var w = new World { Commit = () => new CommitVersionResult.Denied() };
        AssertFailure(await w.RunAsync(), "node_action_denied", 403);
    }

    [Fact]
    public async Task A_denied_folder_fails_the_upload_without_committing()
    {
        var w = new World { Folder = () => new FolderResult.Denied() };
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "node_action_denied", 403);
        Assert.Equal(UploadFailureCodes.Denied, w.Upload.FailureCode);
        Assert.Empty(w.Commits);
    }

    [Theory]
    [InlineData("conflict", 409, "name_conflict")]
    [InlineData("trash", 409, "node_in_trash")]
    public async Task A_folder_that_cannot_be_ensured_fails_the_upload(string kind, int status, string code)
    {
        var w = new World { Folder = () => kind == "conflict" ? new FolderResult.NameConflict() : new FolderResult.NodeInTrash() };
        AssertFailure(await w.RunAsync(), code, status);
        Assert.Equal(code, w.Upload.FailureCode);
    }

    [Theory]
    [InlineData("busy", "storage_busy")]
    [InlineData("unavailable", "blob_unavailable")]
    public async Task A_busy_store_or_a_Blob_that_vanished_at_the_commit_leaves_the_upload_PendingRetry(string kind, string code)
    {
        var w = new World { Commit = () => kind == "busy" ? new CommitVersionResult.Busy() : new CommitVersionResult.BlobUnavailable() };
        var outcome = await w.RunAsync();

        AssertFailure(outcome, code, 503);
        Assert.NotNull(outcome.Failure!.RetryAfterSeconds);
        Assert.Equal(UploadState.PendingRetry, w.Upload.State);
        Assert.True(w.StagingExists);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_busy_folder_leaves_the_upload_PendingRetry()
    {
        var w = new World { Folder = () => new FolderResult.Busy() };
        AssertFailure(await w.RunAsync(), "storage_busy", 503);
        Assert.Equal(UploadState.PendingRetry, w.Upload.State);
    }

    [Fact]
    public async Task Another_process_holding_a_valid_lease_gets_202_and_nothing_is_done()
    {
        var w = new World();
        Assert.Equal(Transition.Applied, w.Upload.ClaimFinalization(FinalizeToken.New(), T0, TimeSpan.FromMinutes(5)));
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "upload_finalizing", 202);
        Assert.Equal(0, w.StoreCalls);
        Assert.Equal(UploadState.Finalizing, w.Upload.State);
    }

    [Fact]
    public async Task A_cancelled_upload_cannot_be_finalized()
    {
        var w = new World();
        w.Upload.Cancel("grant_expired", T0);
        AssertFailure(await w.RunAsync(), "upload_gone", 410);
        Assert.Equal(0, w.StoreCalls);
    }

    [Fact]
    public async Task An_upload_that_is_already_committed_answers_its_result_again()
    {
        var w = new World();
        var first = await w.RunAsync();
        var second = await w.RunAsync();

        Assert.Equal(first.Value!.Result, second.Value!.Result);
        Assert.Single(w.Commits);
    }

    [Fact]
    public async Task Another_Device_cannot_finalize_the_upload()
    {
        var w = new World();
        var outcome = await w.Finalizer().FinalizeAsync(w.Upload.Id.Value, new TusCaller(Guid.NewGuid(), w.Upload.UserId.Value, null), CancellationToken.None);

        AssertFailure(outcome, "upload_not_found", 404);
        Assert.Equal(0, w.StoreCalls);
    }

    [Fact]
    public async Task A_lease_taken_over_during_the_work_stops_the_registration_and_keeps_the_staging_file()
    {
        var w = new World();
        w.OnStore = () =>
        {
            w.Clock.Advance(TimeSpan.FromMinutes(6));
            Assert.Equal(Transition.Applied, w.Upload.RecoverExpiredLease(w.Clock.GetUtcNow(), stagingExists: true));
            Assert.Equal(Transition.Applied, w.Upload.ClaimFinalization(FinalizeToken.New(), w.Clock.GetUtcNow(), TimeSpan.FromMinutes(5)));
        };
        var outcome = await w.RunAsync();

        AssertFailure(outcome, "upload_finalizing", 202);
        Assert.Equal(UploadState.Finalizing, w.Upload.State);
        Assert.True(w.StagingExists);
        Assert.Empty(w.Commits);
        Assert.Empty(w.Published.Published);
    }

    [Fact]
    public async Task A_long_finalization_renews_its_lease()
    {
        var w = new World { Snapshot = new IngestSettingsSnapshot { StoreRetryBaseDelay = TimeSpan.FromMilliseconds(1), FinalizeLease = TimeSpan.FromMilliseconds(50) } };
        var writes = 0;
        // the claim is the first write of the Finalizing upload; wait for two more made by the renewal timer
        w.OnStore = () => { while (writes < 3 && w.Repository.Updated.Wait(TimeSpan.FromSeconds(20))) writes++; };
        var outcome = await w.RunAsync();

        Assert.Null(outcome.Failure);
        Assert.True(writes >= 3, $"the upload was written {writes} times while finalizing");
    }

    [Fact]
    public async Task The_reservation_is_extended_with_the_horizon_before_the_work()
    {
        var w = new World();
        await w.RunAsync();

        Assert.Equal((w.ReservationId, T0 + w.Snapshot.ReservationHorizon), Assert.Single(w.Extensions));
    }

    [Fact]
    public async Task A_second_upload_of_the_same_Ejecucion_extends_again_only_after_half_the_horizon()
    {
        var tracker = new ReservationExtensionTracker();
        var correlation = new CorrelationId(Guid.NewGuid());
        var reservation = Guid.NewGuid();
        var clock = new FakeClock(T0);
        var a = new World(correlation: correlation, reservationId: reservation, clock: clock);
        var b = new World(correlation: correlation, reservationId: reservation, clock: clock);
        var c = new World(correlation: correlation, reservationId: reservation, clock: clock);

        await Run(a, tracker);
        await Run(b, tracker);
        Assert.Single(a.Extensions);
        Assert.Empty(b.Extensions);

        clock.Advance(TimeSpan.FromHours(4)); // more than half of the 7 h horizon
        await Run(c, tracker);
        Assert.Equal((reservation, clock.GetUtcNow() + c.Snapshot.ReservationHorizon), Assert.Single(c.Extensions));
    }

    [Fact]
    public void The_rule_does_not_extend_while_more_than_half_of_the_horizon_is_left()
    {
        var tracker = new ReservationExtensionTracker();
        var id = Guid.NewGuid();
        var horizon = TimeSpan.FromHours(7);
        Assert.True(tracker.TryClaim(id, T0, horizon, TimeSpan.FromMinutes(15)));
        Assert.False(tracker.TryClaim(id, T0 + TimeSpan.FromHours(3), horizon, TimeSpan.FromMinutes(15))); // 4 h left of 7 h
    }

    [Fact]
    public void The_rule_extends_to_now_plus_the_horizon_when_less_than_half_is_left()
    {
        var tracker = new ReservationExtensionTracker();
        var id = Guid.NewGuid();
        var horizon = TimeSpan.FromHours(7);
        Assert.True(tracker.TryClaim(id, T0, horizon, TimeSpan.FromMinutes(15)));
        var later = T0 + TimeSpan.FromHours(4); // 3 h left, under 3.5 h
        Assert.True(tracker.TryClaim(id, later, horizon, TimeSpan.FromMinutes(15)));
        Assert.False(tracker.TryClaim(id, later + TimeSpan.FromHours(3), horizon, TimeSpan.FromMinutes(15))); // the new expiry (later + 7 h) leaves 4 h
    }

    [Fact]
    public void Two_passes_within_the_interval_extend_once_even_if_the_expiry_is_near()
    {
        var tracker = new ReservationExtensionTracker();
        var id = Guid.NewGuid();
        var horizon = TimeSpan.FromMinutes(20); // the reservation is under half of the horizon right after the first pass
        Assert.True(tracker.TryClaim(id, T0, horizon, TimeSpan.FromMinutes(15)));
        Assert.False(tracker.TryClaim(id, T0 + TimeSpan.FromMinutes(11), horizon, TimeSpan.FromMinutes(15))); // 9 min left, but 11 min < interval
        Assert.True(tracker.TryClaim(id, T0 + TimeSpan.FromMinutes(16), horizon, TimeSpan.FromMinutes(15)));
    }

    private static Task Run(World w, ReservationExtensionTracker tracker) =>
        new UploadFinalizer(w.Repository, new PassThrough(), w.Staging, new Settings(w.Snapshot), w.Storage, w.Identity, w.Published, w.Audit, tracker, w.Clock)
            .FinalizeAsync(w.Upload.Id.Value, w.Caller, CancellationToken.None);

    [Fact]
    public async Task An_upload_without_a_reservation_extends_nothing()
    {
        var w = new World(payload: [], withReservation: false);
        await w.RunAsync();
        Assert.Empty(w.Extensions);
    }
}
