using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

internal sealed class MemoryPlan : IRunPlanRepository
{
    public List<BackupRunBatch> Batches { get; } = [];
    public List<BackupRunEntry> Entries { get; } = [];

    public Task<BackupRunBatch?> GetBatchAsync(BackupRunId run, BatchId batch, CancellationToken ct) =>
        Task.FromResult(Batches.FirstOrDefault(b => b.RunId == run && b.BatchId == batch));

    public Task AddBatchAsync(BackupRunBatch batch, IReadOnlyList<BackupRunEntry> entries, CancellationToken ct)
    {
        Batches.Add(batch);
        Entries.AddRange(entries);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<NormalizedKey, BackupRunEntry>> FindByKeysAsync(BackupRunId run, IReadOnlyCollection<NormalizedKey> keys, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<NormalizedKey, BackupRunEntry>>(Entries.Where(e => e.RunId == run && keys.Contains(e.NormalizedKey)).ToDictionary(e => e.NormalizedKey));

    public Task<PlanTotals> GetTotalsAsync(BackupRunId run, CancellationToken ct)
    {
        var mine = Entries.Where(e => e.RunId == run).ToList();
        return Task.FromResult(new PlanTotals(mine.Count, mine.Count(e => e.Kind == EntryKind.File), mine.Count(e => e.Kind == EntryKind.Deletion), mine.Where(e => e.Kind == EntryKind.File).Sum(e => e.Size ?? 0)));
    }

    public Task<PlanClosingTotals> GetClosingTotalsAsync(BackupRunId run, CancellationToken ct)
    {
        var mine = Entries.Where(e => e.RunId == run).ToList();
        var accepted = mine.Where(e => e.Kind == EntryKind.File && e.Classification is EntryClassification.Link or EntryClassification.Upload && e.ErrorCode is null).ToList();
        var links = accepted.Where(e => e.Classification == EntryClassification.Link).ToList();
        var batches = Batches.Where(b => b.RunId == run).ToList();
        return Task.FromResult(new PlanClosingTotals(batches.Count, batches.Sum(b => b.EntryCount), batches.Sum(b => b.DeletionCount),
            accepted.Sum(e => e.ReservedShareBytes), links.Count, links.Count(e => e.State != EntryState.Planned)));
    }

    public Task<IReadOnlyList<BackupRunEntry>> ListByStateAsync(BackupRunId run, EntryState state, int batch, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<BackupRunEntry>> ListLinksAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupRunEntry>>(Entries.Where(e => e.RunId == run && e.Seq > afterSeq && e.Kind == EntryKind.File && e.Classification == EntryClassification.Link
            && e.State == EntryState.Planned && e.ErrorCode is null).OrderBy(e => e.Seq).Take(batch).ToList());
    public Task<IReadOnlyList<BackupRunEntry>> ListPendingUploadsAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupRunEntry>>(Entries.Where(e => e.RunId == run && e.Seq > afterSeq && e.Classification == EntryClassification.Upload && e.UploadId is not null
            && e.ErrorCode is null && e.State is EntryState.Planned or EntryState.Uploading).OrderBy(e => e.Seq).Take(limit).ToList());
    public Task<int> CountPendingUploadsAsync(BackupRunId run, CancellationToken ct) =>
        Task.FromResult(Entries.Count(e => e.RunId == run && e.Classification == EntryClassification.Upload && e.UploadId is not null && e.ErrorCode is null && e.State is EntryState.Planned or EntryState.Uploading));
    public Task<IReadOnlyList<BackupRunEntry>> ListDeletionsAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupRunEntry>>(Entries.Where(e => e.RunId == run && e.Seq > afterSeq && e.Kind == EntryKind.Deletion && e.State == EntryState.Planned && e.ErrorCode is null)
            .OrderBy(e => e.Seq).Take(batch).ToList());
    public Task<int> CountPendingDeletionsAsync(BackupRunId run, CancellationToken ct) =>
        Task.FromResult(Entries.Count(e => e.RunId == run && e.Kind == EntryKind.Deletion && e.State == EntryState.Planned && e.ErrorCode is null));
    public Task<IReadOnlyList<string>> ListDeletionSourcesAsync(BackupRunId run, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Entries.Where(e => e.RunId == run && e.Kind == EntryKind.Deletion && e.State == EntryState.Planned && e.ErrorCode is null).Select(e => e.SourceName).Distinct().ToList());
    public Task<IReadOnlySet<NodeId>> FindSeenByLaterRunsAsync(BackupJobId job, DateTimeOffset after, BackupRunId origin, IReadOnlyCollection<NodeId> nodes, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<NodeId>>(Seen.Where(nodes.Contains).ToHashSet());
    public HashSet<NodeId> Seen { get; } = [];
    public Task<BackupRunEntry?> GetEntryAsync(BackupRunId run, EntryId entry, CancellationToken ct) =>
        Task.FromResult(Entries.FirstOrDefault(e => e.RunId == run && e.EntryId == entry));
    public Task<BackupRunEntry?> FindByUploadIdAsync(UploadId upload, CancellationToken ct) =>
        Task.FromResult(Entries.FirstOrDefault(e => e.UploadId == upload));
    public Task UpdateEntriesAsync(IReadOnlyList<BackupRunEntry> entries, CancellationToken ct)
    {
        foreach (var e in entries)
        {
            var i = Entries.FindIndex(x => x.RunId == e.RunId && x.EntryId == e.EntryId);
            if (i >= 0) Entries[i] = e;
        }
        return Task.CompletedTask;
    }

    public List<RunIssue> Issues { get; } = [];
    public Task<int> AddIssuesAsync(BackupRunId run, IReadOnlyList<RunIssue> issues, int max, CancellationToken ct)
    {
        var take = issues.Take(Math.Max(0, max - Issues.Count(i => i.RunId == run))).ToList();
        Issues.AddRange(take);
        return Task.FromResult(take.Count);
    }
    public Task<IReadOnlyList<EntryTally>> TallyAsync(BackupRunId run, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<EntryTally>>([.. Entries.Where(e => e.RunId == run).GroupBy(e => (e.Kind, e.State, e.ErrorCode))
            .Select(g => new EntryTally(g.Key.Kind, g.Key.State, g.Key.ErrorCode, g.Count(), g.Sum(e => e.Size ?? 0)))]);
    public Task<IReadOnlyList<BackupRunEntry>> ListFailedAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupRunEntry>>(Entries.Where(e => e.RunId == run && e.Seq > afterSeq && e.ErrorCode != null
            && e.State is EntryState.Failed or EntryState.HashMismatch or EntryState.Skipped).OrderBy(e => e.Seq).Take(limit).ToList());
    public Task<IReadOnlyList<RunIssue>> ListIssuesAsync(BackupRunId run, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RunIssue>>(Issues.Where(i => i.RunId == run).ToList());
    public Task<int> PurgeEntriesAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct) => throw new NotImplementedException();
}

internal sealed class FixedLimits : IBackupLimits
{
    private long _maxFileBytes = 1L << 40;
    public int MaxFileBytesReads { get; private set; }
    public long MaxFileBytes { get { MaxFileBytesReads++; return _maxFileBytes; } set => _maxFileBytes = value; }
    public int MaxNodeDepth { get; set; } = 32;
}

public sealed class ManifestBatchTests
{
    private const string HashA = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HashB = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string HashC = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public MemoryPlan Plan { get; } = new();
        public FixedLimits Limits { get; } = new();
        public BackupRun Run { get; private set; } = null!;
        public BackupJob Job { get; private set; } = null!;
        public Dictionary<string, PathLookup> Current { get; } = [];
        public HashSet<string> Linkable { get; } = [];
        public List<UploadGrant> Registered { get; } = [];
        public List<string> Cancelled { get; } = [];
        public List<IReadOnlyList<string>> LookupCalls { get; } = [];
        public Action? BeforeStore { get; set; }

        public async Task InitAsync(DeleteMode mode = DeleteMode.Keep)
        {
            Job = await World.StoredJobAsync();
            Run = BackupRun.Open(BackupRunId.New(), Job, RunTrigger.Scheduled, 1, JobWorld.Now.AddMinutes(-5));
            World.Runs.Stored.Add(Run);
            _ = mode;
        }

        public SubmitManifestBatch Use()
        {
            var (ingestion, g) = Fake<IStorageIngestion>.Create();
            g.Members[nameof(IStorageIngestion.ValidateName)] = a =>
                string.IsNullOrWhiteSpace((string)a[0]!) ? new NameValidationResult.Invalid("invalid_name") : new NameValidationResult.Ok(((string)a[0]!).Trim().ToUpperInvariant());
            g.Members[nameof(IStorageIngestion.GetCurrentFilesAsync)] = a =>
            {
                var paths = (IReadOnlyList<string>)a[1]!;
                LookupCalls.Add(paths);
                return (IReadOnlyList<PathLookup>)[.. paths.Select(p => Current.TryGetValue(p, out var l) ? l : new PathLookup.Missing())];
            };
            g.Members[nameof(IStorageIngestion.IsBlobLinkableAsync)] = a => Linkable.Contains((string)a[0]!);

            var (queries, q) = Fake<IStorageQueries>.Create();
            q.Members[nameof(IStorageQueries.GetAncestorIdsAsync)] = a => (IReadOnlyList<Guid>)[(Guid)a[0]!, World.Space];

            var (uploads, u) = Fake<IIngestUploads>.Create();
            u.Members[nameof(IIngestUploads.RegisterAsync)] = a =>
            {
                BeforeStore?.Invoke();
                var grants = (IReadOnlyList<UploadGrant>)a[0]!;
                Registered.AddRange(grants);
                return (IReadOnlyList<RegisteredUpload>)[.. grants.Select(x => new RegisteredUpload(x.GrantKey, "up-" + x.GrantKey))];
            };
            u.Members[nameof(IIngestUploads.CancelUploadsAsync)] = a =>
            {
                Cancelled.AddRange((IReadOnlyCollection<string>)a[0]!);
                return 0;
            };

            return new SubmitManifestBatch(World.Support(), World.Runs, World.Jobs, Plan, new InlineUnitOfWork(), ingestion, queries, uploads, Limits,
                new ReservationExtender(ingestion, World.Settings, new BackupReservationTracker(), World.Terminator(), World.Clock));
        }

        public Task<JobOutcome<ManifestResult>> SendAsync(ManifestCommand command, CurrentPrincipal? principal = null) =>
            Use().ExecuteAsync(principal ?? World.DevicePrincipal, Run.Id.Value, command, null, default);
    }

    private static ManifestFile F(string path, long size = 10, string hash = HashA, string mtime = "2026-12-01T10:00:00Z", string source = "DCIM") =>
        new(source, path, size, mtime, hash);

    private static ManifestCommand Cmd(IReadOnlyList<ManifestFile>? files = null, IReadOnlyList<ManifestDeletion>? deletions = null, Guid? batch = null) =>
        new(batch ?? Guid.NewGuid(), files ?? [], deletions ?? []);

    private static void Same(string?[] expected, IEnumerable<string?> actual)
    {
        var list = actual.ToList();
        Assert.True(expected.SequenceEqual(list), $"expected [{string.Join(", ", expected)}] but was [{string.Join(", ", list)}]");
    }

    private static string Hex(string hash) => hash["sha256:".Length..];

    [Fact]
    public async Task Files_are_classified_unchanged_link_or_upload_with_the_proof_of_possession()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Current["DCIM/a.jpg"] = new PathLookup.File(Guid.NewGuid(), Hex(HashA), 10, DateTimeOffset.UtcNow);
        r.Linkable.Add(Hex(HashB));

        var outcome = await r.SendAsync(Cmd([F("a.jpg", hash: HashA), F("b.jpg", hash: HashB), F("c.jpg", hash: HashC)]));

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(["unchanged", "link", "upload"], outcome.Value!.Entries.Select(e => e.Result));
        Assert.Null(outcome.Value.Entries[0].UploadId);
        Assert.Null(outcome.Value.Entries[1].UploadId);
        Assert.NotNull(outcome.Value.Entries[2].UploadId);
        var grant = Assert.Single(r.Registered);
        Assert.Equal(r.Run.Id.Value, grant.CorrelationId);
        Assert.Equal(r.Run.DeviceRootNodeId.Value, grant.BaseNodeId);
        Assert.Equal("DCIM", grant.RelativeDirectory);
        Assert.Equal("c.jpg", grant.FileName);
        Assert.Equal(Hex(HashC), grant.Sha256);
        Assert.Equal(3, r.Plan.Entries.Count);
    }

    [Fact]
    public async Task Upload_grants_keep_the_subfolders_of_the_path()
    {
        var r = new Rig();
        await r.InitAsync();

        var outcome = await r.SendAsync(Cmd([F("2026/12/a.jpg")]));

        Assert.True(outcome.IsOk, outcome.Code);
        var grant = Assert.Single(r.Registered);
        Assert.Equal("DCIM/2026/12", grant.RelativeDirectory);
        Assert.Equal("DCIM/2026/12/a.jpg", grant.NodePath);
    }

    // settings.md §7.2: a use case reads a business setting once, when it starts.
    [Fact]
    public async Task A_batch_reads_the_maximum_file_size_once()
    {
        var r = new Rig();
        await r.InitAsync();

        var outcome = await r.SendAsync(Cmd([F("a.jpg"), F("b.jpg"), F("c.jpg")]));

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(1, r.Limits.MaxFileBytesReads);
    }

    [Fact]
    public async Task Entries_with_errors_report_their_code_by_index_and_are_not_stored()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Limits.MaxFileBytes = 100;

        var outcome = await r.SendAsync(Cmd([
            F("ok.jpg"),
            F("../x.jpg"),
            F("a/ /b.jpg"),
            F("x.jpg", source: "NOPE"),
            F("big.jpg", size: 101),
            F("neg.jpg", size: -1),
            F("t.jpg", mtime: "yesterday"),
            F("h.jpg", hash: "sha256:ABC"),
            F(string.Join('/', Enumerable.Repeat("d", 70)) + "/f.jpg"),
        ]));

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(
            ["upload", "error", "error", "error", "error", "error", "error", "error", "error"],
            outcome.Value!.Entries.Select(e => e.Result));
        Same(
            [null, "invalid_path", "invalid_name", "unknown_source", "invalid_size", "invalid_size", "invalid_mtime", "invalid_hash", "invalid_path"],
            outcome.Value.Entries.Select(e => e.Code));
        Assert.Equal(Enumerable.Range(0, 9), outcome.Value.Entries.Select(e => e.Index));
        Assert.Single(r.Plan.Entries);
        Assert.Single(r.Registered);
    }

    [Fact]
    public async Task Resending_a_batch_returns_the_stored_response_and_registers_nothing_more()
    {
        var r = new Rig();
        await r.InitAsync();
        var cmd = Cmd([F("a.jpg"), F("b.jpg", hash: HashB), F("../bad")], [new ManifestDeletion("DCIM", "old.jpg")]);

        var first = await r.SendAsync(cmd);
        var registered = r.Registered.Count;
        r.Current["DCIM/a.jpg"] = new PathLookup.File(Guid.NewGuid(), Hex(HashA), 10, DateTimeOffset.UtcNow);
        var second = await r.SendAsync(cmd);

        Assert.Equal(registered, r.Registered.Count);
        Assert.Single(r.Plan.Batches);
        Assert.Equal(first.Value!.Entries.Select(e => (e.Index, e.EntryId, e.Result, e.UploadId, e.Code)), second.Value!.Entries.Select(e => (e.Index, e.EntryId, e.Result, e.UploadId, e.Code)));
        Assert.Equal(first.Value.Deletions.Select(e => (e.Index, e.EntryId, e.Result)), second.Value.Deletions.Select(e => (e.Index, e.EntryId, e.Result)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Resending_any_batch_in_any_state_of_the_Run_returns_the_same_response(int variant)
    {
        var r = new Rig();
        await r.InitAsync();
        var cmd = variant switch
        {
            1 => Cmd([F("a.jpg")]),
            2 => Cmd([F("a.jpg"), F("a.jpg")]),
            3 => Cmd([F("A.JPG"), F("a.jpg", size: 11)], [new ManifestDeletion("DCIM", "a.jpg")]),
            _ => Cmd([], [new ManifestDeletion("DCIM", "x"), new ManifestDeletion("DCIM", "X")]),
        };
        var first = await r.SendAsync(cmd);
        Assert.True(first.IsOk, first.Code);

        r.Run.Cancel(EndReasons.UserStopped, JobWorld.Now);
        var again = await r.SendAsync(cmd);

        Assert.True(again.IsOk, again.Code);
        Assert.Equal(first.Value!.Entries, again.Value!.Entries);
        Assert.Equal(first.Value.Deletions, again.Value.Deletions);
    }

    [Fact]
    public async Task The_same_batchId_with_another_body_is_batch_id_reused()
    {
        var r = new Rig();
        await r.InitAsync();
        var id = Guid.NewGuid();
        Assert.True((await r.SendAsync(Cmd([F("a.jpg")], batch: id))).IsOk);

        var other = await r.SendAsync(Cmd([F("a.jpg", size: 11)], batch: id));

        Assert.False(other.IsOk);
        Assert.Equal(JobErrorCodes.BatchIdReused, other.Code);
    }

    [Fact]
    public async Task Same_entries_in_another_order_are_another_body()
    {
        var r = new Rig();
        await r.InitAsync();
        var id = Guid.NewGuid();
        Assert.True((await r.SendAsync(Cmd([F("a.jpg"), F("b.jpg")], batch: id))).IsOk);

        var other = await r.SendAsync(Cmd([F("b.jpg"), F("a.jpg")], batch: id));

        Assert.Equal(JobErrorCodes.BatchIdReused, other.Code);
    }

    [Fact]
    public async Task A_duplicate_in_the_batch_is_duplicate_entry_when_identical_and_name_conflict_when_not()
    {
        var r = new Rig();
        await r.InitAsync();

        var outcome = await r.SendAsync(Cmd([F("a.jpg"), F("A.JPG"), F("a.jpg", size: 11), F("b.jpg"), F("B.jpg", hash: HashB)]));

        Assert.Equal(["upload", "error", "error", "upload", "error"], outcome.Value!.Entries.Select(e => e.Result));
        Assert.Equal([null, "duplicate_entry", "name_conflict", null, "name_conflict"], outcome.Value.Entries.Select(e => e.Code));
        Assert.Equal(2, r.Plan.Entries.Count);
    }

    [Fact]
    public async Task The_same_key_in_another_batch_conflicts_with_the_stored_entry()
    {
        var r = new Rig();
        await r.InitAsync();
        Assert.True((await r.SendAsync(Cmd([F("a.jpg")]))).IsOk);

        var same = await r.SendAsync(Cmd([F("a.jpg")]));
        var other = await r.SendAsync(Cmd([F("a.jpg", size: 99)]));

        Assert.Equal("duplicate_entry", same.Value!.Entries[0].Code);
        Assert.Equal("name_conflict", other.Value!.Entries[0].Code);
        Assert.Single(r.Plan.Entries);
    }

    [Fact]
    public async Task A_file_beats_a_deletion_of_the_same_key_in_the_same_batch_and_in_a_later_one()
    {
        var r = new Rig();
        await r.InitAsync();

        var same = await r.SendAsync(Cmd([F("a.jpg")], [new ManifestDeletion("DCIM", "A.jpg")]));
        var later = await r.SendAsync(Cmd(deletions: [new ManifestDeletion("DCIM", "a.jpg")]));

        Assert.Equal("ignored_conflicts_with_file", same.Value!.Deletions[0].Result);
        Assert.Equal("ignored_conflicts_with_file", later.Value!.Deletions[0].Result);
        Assert.Single(r.Plan.Entries);
    }

    [Fact]
    public async Task Deletions_are_ignored_in_keep_mode_and_accepted_when_propagating()
    {
        var keep = new Rig();
        await keep.InitAsync();
        var kept = await keep.SendAsync(Cmd(deletions: [new ManifestDeletion("DCIM", "gone.jpg")]));
        Assert.Equal("ignored_keep_mode", kept.Value!.Deletions[0].Result);
        Assert.Null(kept.Value.Deletions[0].EntryId);

        var propagate = new Rig();
        await propagate.InitAsync();
        propagate.Run.GetType().GetProperty(nameof(BackupRun.DeleteModeSnapshot))!.SetValue(propagate.Run, DeleteMode.Propagate);
        var accepted = await propagate.SendAsync(Cmd(deletions: [new ManifestDeletion("DCIM", "gone.jpg"), new ManifestDeletion("DCIM", "GONE.jpg"), new ManifestDeletion("OTHER", "x")]));

        Assert.Equal(["accepted", "error", "error"], accepted.Value!.Deletions.Select(d => d.Result));
        Same([null, "duplicate_entry", "unknown_source"], accepted.Value.Deletions.Select(d => d.Code));
        var stored = Assert.Single(propagate.Plan.Entries);
        Assert.Equal(EntryKind.Deletion, stored.Kind);
    }

    [Fact]
    public async Task A_Node_that_is_not_a_file_is_a_name_conflict()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Current["DCIM/a"] = new PathLookup.NotAFile("Folder");

        var outcome = await r.SendAsync(Cmd([F("a")]));

        Assert.Equal("error", outcome.Value!.Entries[0].Result);
        Assert.Equal("name_conflict", outcome.Value.Entries[0].Code);
    }

    [Fact]
    public async Task A_future_mtime_is_a_warning_and_the_entry_is_admitted()
    {
        var r = new Rig();
        await r.InitAsync();

        var outcome = await r.SendAsync(Cmd([F("a.jpg", mtime: "2027-12-10T09:00:00Z"), F("b.jpg", mtime: "2026-12-10T09:03:00Z")]));

        Assert.Equal(["upload", "upload"], outcome.Value!.Entries.Select(e => e.Result));
        Assert.Equal(["future_mtime"], outcome.Value.Entries[0].Warnings);
        Assert.True(outcome.Value.Entries[1].Warnings is null or { Count: 0 });
    }

    [Fact]
    public async Task Syntactically_invalid_batches_are_invalid_batch()
    {
        var r = new Rig();
        await r.InitAsync();

        Assert.Equal(JobErrorCodes.InvalidBatch, (await r.SendAsync(Cmd())).Code);
        Assert.Equal(JobErrorCodes.InvalidBatch, (await r.SendAsync(Cmd([F("a.jpg")], batch: Guid.Empty))).Code);
        Assert.Equal(JobErrorCodes.BatchTooLarge, (await r.SendAsync(Cmd([.. Enumerable.Range(0, 1001).Select(i => F($"f{i}.jpg"))]))).Code);
        Assert.Empty(r.Plan.Batches);
    }

    [Fact]
    public async Task A_terminated_Run_is_run_not_active_and_a_closed_plan_is_plan_closed()
    {
        var done = new Rig();
        await done.InitAsync();
        done.Run.Cancel(EndReasons.UserStopped, JobWorld.Now);
        Assert.Equal(JobErrorCodes.RunNotActive, (await done.SendAsync(Cmd([F("a.jpg")]))).Code);

        var closing = new Rig();
        await closing.InitAsync();
        closing.Run.BeginClosing(JobWorld.Now);
        Assert.Equal(JobErrorCodes.PlanClosed, (await closing.SendAsync(Cmd([F("a.jpg")]))).Code);
        Assert.Empty(closing.Registered);
    }

    [Fact]
    public async Task A_plan_over_the_limit_is_plan_too_large()
    {
        var r = new Rig { };
        r.World.Settings = Snapshot.Settings();
        await r.InitAsync();
        var max = r.World.Settings.Current.PlanMaxEntries;
        for (var i = 0; i < max; i++)
            r.Plan.Entries.Add(new BackupRunEntry { RunId = r.Run.Id, NormalizedKey = new NormalizedKey("k" + i), Kind = EntryKind.File });

        var outcome = await r.SendAsync(Cmd([F("a.jpg")]));

        Assert.Equal(JobErrorCodes.PlanTooLarge, outcome.Code);
    }

    [Fact]
    public async Task A_batch_that_loses_the_race_with_the_closing_cancels_the_uploads_it_registered()
    {
        var r = new Rig();
        await r.InitAsync();
        r.BeforeStore = () => r.Run.BeginClosing(JobWorld.Now);

        var outcome = await r.SendAsync(Cmd([F("a.jpg")]));

        Assert.Equal(JobErrorCodes.PlanClosed, outcome.Code);
        Assert.Equal(r.Registered.Select(g => "up-" + g.GrantKey), r.Cancelled);
        Assert.Empty(r.Plan.Batches);
    }

    [Fact]
    public async Task The_Run_of_another_Device_is_run_not_found_and_a_PWA_session_is_refused()
    {
        var r = new Rig();
        await r.InitAsync();
        var other = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), r.World.Owner, GlobalRole.User, null, null, SessionKind.Device);

        Assert.Equal(JobErrorCodes.RunNotFound, (await r.SendAsync(Cmd([F("a.jpg")]), other)).Code);
        Assert.Equal(JobErrorCodes.InteractiveSessionRequired, (await r.SendAsync(Cmd([F("a.jpg")]), r.World.Pwa)).Code);
        Assert.Empty(r.Plan.Batches);
    }

    [Fact]
    public async Task Paths_are_looked_up_in_chunks_of_at_most_1000()
    {
        var r = new Rig();
        await r.InitAsync();

        await r.SendAsync(Cmd([.. Enumerable.Range(0, 1000).Select(i => F($"f{i}.jpg"))]));

        Assert.All(r.LookupCalls, c => Assert.True(c.Count <= 1000));
        Assert.Equal(1000, r.LookupCalls.Sum(c => c.Count));
    }
}
