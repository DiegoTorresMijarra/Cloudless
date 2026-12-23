using DeviceCloud.Backup.Application.Settings;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>
/// Issue 0112: classifies a batch of the manifest, idempotently by <c>batchId</c> (protocolo-backup.md 4.5, backup.md 6.4). A batch only
/// classifies: it creates no Version and reserves nothing. The other modules are called outside the Backup transaction; every step is
/// idempotent, so a resend after a failure reuses what the first attempt registered (backup.md 6.14).
/// </summary>
public sealed partial class SubmitManifestBatch(JobSupport support, IBackupRunRepository runs, IBackupJobRepository jobs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork,
    IStorageIngestion ingestion, IStorageQueries queries, IIngestUploads uploads, IBackupLimits limits, ReservationExtender extender)
{
    private const string NotStoredReason = "manifest_batch_not_stored";
    private const int LookupChunk = 1000;

    private const string Error = "error", Unchanged = "unchanged", Link = "link", Upload = "upload", Accepted = "accepted";
    private const string IgnoredKeep = "ignored_keep_mode", IgnoredConflict = "ignored_conflicts_with_file";
    private const string InvalidPath = "invalid_path", InvalidName = "invalid_name", UnknownSource = "unknown_source", DuplicateEntry = "duplicate_entry",
        NameConflict = "name_conflict", InvalidSize = "invalid_size", InvalidMTime = "invalid_mtime", InvalidHash = "invalid_hash",
        MaxDepthExceeded = "max_depth_exceeded", FutureMTime = "future_mtime";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?Z$")]
    private static partial Regex MTimePattern();

    [GeneratedRegex("^sha256:[0-9a-f]{64}$")]
    private static partial Regex HashPattern();

    /// <summary>One item of the batch with what validation and the conflict stage found out.</summary>
    private sealed class Item
    {
        public required int Index { get; init; }
        public required bool IsFile { get; init; }
        public required Guid EntryId { get; init; }
        public string? Code { get; set; }
        public JobSource? Source { get; init; }
        public string Path { get; init; } = "";
        public string Key { get; init; } = "";
        public IReadOnlyList<string> Segments { get; init; } = [];
        public long Size { get; init; }
        public DateTimeOffset MTime { get; init; }
        public string Hex { get; init; } = "";
        public IReadOnlyList<string>? Warnings { get; init; }

        // Set by the conflict stage.
        public string? Result { get; set; }
        public bool Store { get; set; }

        public Item Fresh() => (Item)MemberwiseClone();
    }

    private sealed record Classified(EntryClassification Class, string? UploadId);

    private sealed record Classification(IReadOnlyDictionary<int, Classified> Classes, IReadOnlySet<int> NotFiles, IReadOnlyCollection<string> Registered);

    private sealed record Saved(JobOutcome<ManifestResult> Outcome, bool Stored, bool Replayed);

    public async Task<JobOutcome<ManifestResult>> ExecuteAsync(CurrentPrincipal principal, Guid runId, ManifestCommand command, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.Device) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.InteractiveSessionRequired);
        var settings = support.Settings;
        var files = command.Entries ?? [];
        var deletions = command.Deletions ?? [];
        if (command.BatchId == Guid.Empty || files.Count + deletions.Count == 0) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.InvalidBatch);
        if (files.Count + deletions.Count > settings.ManifestBatchMaxEntries) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.BatchTooLarge);

        var (run, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.manifest", sourceAddress, ct);
        if (run is null) return JobOutcome.Fail<ManifestResult>(code!);

        var requestHash = Hash(command);
        var batchId = new BatchId(command.BatchId);

        // Idempotency comes first: the same body gets its response even when the plan is closed or the Run is over.
        var known = await plan.GetBatchAsync(run.Id, batchId, ct);
        if (known is not null) return Replay(known, requestHash);

        if (run.IsTerminal) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.RunNotActive);
        if (run.PlanPhase != PlanPhase.Open) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.PlanClosed);

        var job = await jobs.GetAsync(run.JobId, ct);
        var validated = await ValidateAsync(run, requestHash, job?.Sources ?? [], files, deletions, settings, ct);
        var mode = run.DeleteModeSnapshot;

        var early = await ResolveAsync(run.Id, validated, new HashSet<int>(), mode, ct);
        var totals = await plan.GetTotalsAsync(run.Id, ct);
        if (totals.Entries + early.Count(i => i.Store) > settings.PlanMaxEntries) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.PlanTooLarge);

        var classification = await ClassifyAsync(run, early.Where(i => i.Store && i.IsFile).ToList(), ct);

        var now = support.Now;
        var saved = await unitOfWork.ExecuteAsync(
            innerCt => SaveAsync(run.Id, batchId, requestHash, command, validated, classification, mode, now, settings, innerCt), ct);

        // A resend of the same body (a parallel request got there first) registers the same grants: nothing to cancel.
        if (!saved.Replayed)
        {
            var kept = saved.Stored ? saved.Outcome.Value!.Entries.Select(e => e.UploadId).OfType<string>().ToHashSet(StringComparer.Ordinal) : [];
            await CancelAsync([.. classification.Registered.Where(u => !kept.Contains(u))], ct);
        }
        if (saved.Outcome.IsOk && !await extender.ExtendAsync(run.Id.Value, run.QuotaReservationId, JobSupport.ActorOf(principal), sourceAddress, ct))
            return JobOutcome.Fail<ManifestResult>(JobErrorCodes.RunNotActive);
        return saved.Outcome;
    }

    private async Task<Saved> SaveAsync(BackupRunId runId, BatchId batchId, string requestHash, ManifestCommand command, IReadOnlyList<Item> validated,
        Classification classification, DeleteMode mode, DateTimeOffset now, BackupSettingsSnapshot settings, CancellationToken ct)
    {
        var run = await runs.LockAsync(runId, ct);
        if (run is null) return new Saved(JobOutcome.Fail<ManifestResult>(JobErrorCodes.RunNotFound), false, false);

        var known = await plan.GetBatchAsync(runId, batchId, ct);
        if (known is not null)
        {
            var replay = Replay(known, requestHash);
            return new Saved(replay, false, replay.IsOk);
        }
        if (run.IsTerminal) return new Saved(JobOutcome.Fail<ManifestResult>(JobErrorCodes.RunNotActive), false, false);
        if (run.PlanPhase != PlanPhase.Open) return new Saved(JobOutcome.Fail<ManifestResult>(JobErrorCodes.PlanClosed), false, false);

        var items = await ResolveAsync(runId, validated, classification.NotFiles, mode, ct);
        foreach (var lost in items.Where(i => i is { IsFile: true, Store: true } && !classification.Classes.ContainsKey(i.Index)))
        {
            lost.Code = NameConflict;
            lost.Store = false;
        }
        var totals = await plan.GetTotalsAsync(runId, ct);
        var toStore = items.Count(i => i.Store);
        if (totals.Entries + toStore > settings.PlanMaxEntries) return new Saved(JobOutcome.Fail<ManifestResult>(JobErrorCodes.PlanTooLarge), false, false);

        var fileResults = new List<ManifestFileResult>();
        var deletionResults = new List<ManifestDeletionResult>();
        var entries = new List<BackupRunEntry>();
        var seq = totals.Entries;
        foreach (var item in items)
        {
            if (item.IsFile)
            {
                if (item.Code is not null) { fileResults.Add(new ManifestFileResult(item.Index, null, Error, null, item.Code)); continue; }
                var c = classification.Classes[item.Index];
                var result = c.Class switch { EntryClassification.Unchanged => Unchanged, EntryClassification.Link => Link, _ => Upload };
                fileResults.Add(new ManifestFileResult(item.Index, item.EntryId, result, c.UploadId, null, item.Warnings));
                entries.Add(Entry(runId, batchId, item, c, ++seq, now));
            }
            else
            {
                if (item.Code is not null) { deletionResults.Add(new ManifestDeletionResult(item.Index, null, Error, item.Code)); continue; }
                deletionResults.Add(new ManifestDeletionResult(item.Index, item.Store ? item.EntryId : null, item.Result!));
                if (item.Store) entries.Add(Entry(runId, batchId, item, null, ++seq, now));
            }
        }

        var response = new ManifestResult(batchId.Value, fileResults, deletionResults);
        await plan.AddBatchAsync(new BackupRunBatch
        {
            RunId = runId, BatchId = batchId, RequestHash = requestHash, EntryCount = command.Entries.Count, DeletionCount = command.Deletions.Count,
            ReceivedAt = now, Response = JsonSerializer.Serialize(response, Json),
        }, entries, ct);
        run.TouchActivity(now);
        await runs.UpdateAsync(run, ct);
        return new Saved(JobOutcome.Ok(response), true, false);
    }

    private static BackupRunEntry Entry(BackupRunId runId, BatchId batchId, Item item, Classified? c, long seq, DateTimeOffset now) => new()
    {
        RunId = runId, EntryId = new EntryId(item.EntryId), Seq = seq, BatchId = batchId,
        Kind = item.IsFile ? EntryKind.File : EntryKind.Deletion,
        SourceName = item.Source!.Name, RelativePath = item.Path, NormalizedKey = new NormalizedKey(item.Key),
        Size = item.IsFile ? item.Size : null, SourceMTime = item.IsFile ? item.MTime : null, Sha256 = item.IsFile ? item.Hex : null,
        Classification = c?.Class,
        State = c?.Class == EntryClassification.Unchanged ? EntryState.Unchanged : EntryState.Planned,
        UploadId = c?.UploadId is { } u ? new UploadId(u) : null,
        ReservedShareBytes = c is { Class: not EntryClassification.Unchanged } ? item.Size : 0,
        Attempts = 0, UpdatedAt = now,
    };

    private static JobOutcome<ManifestResult> Replay(BackupRunBatch known, string requestHash)
    {
        if (!string.Equals(known.RequestHash, requestHash, StringComparison.Ordinal)) return JobOutcome.Fail<ManifestResult>(JobErrorCodes.BatchIdReused);
        var response = JsonSerializer.Deserialize<ManifestResult>(known.Response, Json)!;
        return JobOutcome.Ok(response with { Entries = response.Entries ?? [], Deletions = response.Deletions ?? [] });
    }

    /// <summary>Hash of the re-serialization of the body, items in the received order (a reordered body is another body).</summary>
    private static string Hash(ManifestCommand command) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command, Json)));

    /// <summary>Stable for the same body of the same Run: every attempt names the entry, and so the grant of Ingest, the same way.</summary>
    private static Guid EntryIdOf(Guid runId, Guid batchId, string requestHash, int kind, int index) =>
        ManifestEntryIds.Of(runId, batchId, requestHash, kind, index);

    /// <summary>Validation of every item by the rules of protocolo-backup.md 4.5; the first violated rule is the code.</summary>
    private async Task<List<Item>> ValidateAsync(BackupRun run, string requestHash, IReadOnlyList<JobSource> sources, IReadOnlyList<ManifestFile> files,
        IReadOnlyList<ManifestDeletion> deletions, BackupSettingsSnapshot s, CancellationToken ct)
    {
        var maxFileBytes = limits.MaxFileBytes; // Once per batch, not once per entry.
        var pathLimits = new PathLimits(s.PathMaxChars, s.PathMaxSegments);
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Normalize(string name)
        {
            if (names.TryGetValue(name, out var cached)) return cached;
            var normalized = ingestion.ValidateName(name) is NameValidationResult.Ok ok ? ok.NormalizedName : null;
            names[name] = normalized;
            return normalized;
        }

        int? depth = null;
        var items = new List<Item>(files.Count + deletions.Count);
        var futureLimit = support.Now + s.FutureMTimeTolerance;
        var batch = Guid.Empty;

        (JobSource? Source, string? Key, IReadOnlyList<string> Segments, string? Code) Locate(string? source, string? path)
        {
            var normalizedSource = source is null ? null : Normalize(source);
            var jobSource = normalizedSource is null ? null : sources.FirstOrDefault(x => x.NormalizedName == normalizedSource);
            if (jobSource is null) return (null, null, [], UnknownSource);
            IReadOnlyList<string> segments;
            try { segments = RelativePathKey.Split(path ?? "", pathLimits); }
            catch (BackupDomainException) { return (jobSource, null, [], InvalidPath); }
            foreach (var segment in segments)
                if (Normalize(segment) is null) return (jobSource, null, segments, InvalidName);
            var key = RelativePathKey.Create(jobSource.NormalizedName, path!, segment => Normalize(segment)!, pathLimits).Value;
            return (jobSource, key, segments, null);
        }

        // The batch id enters the entry ids through the request hash, which already covers the whole body.
        Guid Id(int kind, int index) => EntryIdOf(run.Id.Value, batch, requestHash, kind, index);

        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            var (source, key, segments, code) = Locate(f.Source, f.Path);
            var mtime = default(DateTimeOffset);
            if (code is null)
            {
                if (f.Size < 0 || f.Size > maxFileBytes) code = InvalidSize;
                else if (!TryParseMTime(f.Mtime, out mtime)) code = InvalidMTime;
                else if (f.Sha256 is null || !HashPattern().IsMatch(f.Sha256)) code = InvalidHash;
                else
                {
                    depth ??= (await queries.GetAncestorIdsAsync(run.DeviceRootNodeId.Value, ct)).Count;
                    if (depth.Value + 1 + segments.Count > limits.MaxNodeDepth) code = MaxDepthExceeded;
                }
            }
            items.Add(new Item
            {
                Index = i, IsFile = true, EntryId = Id(0, i), Code = code, Source = source, Path = f.Path ?? "", Key = key ?? "", Segments = segments,
                Size = f.Size, MTime = mtime, Hex = code is null ? f.Sha256!["sha256:".Length..] : "",
                Warnings = code is null && mtime > futureLimit ? [FutureMTime] : null,
            });
        }

        for (var i = 0; i < deletions.Count; i++)
        {
            var d = deletions[i];
            var (source, key, segments, code) = Locate(d.Source, d.Path);
            items.Add(new Item { Index = i, IsFile = false, EntryId = Id(1, i), Code = code, Source = source, Path = d.Path ?? "", Key = key ?? "", Segments = segments });
        }
        return items;
    }

    private static bool TryParseMTime(string? value, out DateTimeOffset mtime)
    {
        mtime = default;
        if (value is null || !MTimePattern().IsMatch(value)) return false;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out mtime);
    }

    /// <summary>
    /// Normalized-key rules (protocolo-backup.md 4.5): a second file with the same key is <c>duplicate_entry</c> when identical and
    /// <c>name_conflict</c> otherwise; a file wins over a deletion; in Keep mode deletions are not recorded. Works on copies of the
    /// validated items, so it can run twice (before the calls to the other modules and again inside the transaction).
    /// </summary>
    private async Task<List<Item>> ResolveAsync(BackupRunId runId, IReadOnlyList<Item> validated, IReadOnlySet<int> notFiles, DeleteMode mode, CancellationToken ct)
    {
        var items = validated.Select(i => i.Fresh()).ToList();
        foreach (var item in items.Where(i => i.IsFile && notFiles.Contains(i.Index))) item.Code = NameConflict;

        var keys = items.Where(i => i.Code is null).Select(i => new NormalizedKey(i.Key)).Distinct().ToList();
        var stored = keys.Count == 0 ? new Dictionary<NormalizedKey, BackupRunEntry>() : await plan.FindByKeysAsync(runId, keys, ct);

        var firstFile = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => i.IsFile && i.Code is null))
        {
            if (stored.TryGetValue(new NormalizedKey(item.Key), out var existing))
            {
                var same = existing is { Kind: EntryKind.File } && existing.Size == item.Size && existing.SourceMTime == item.MTime
                           && string.Equals(existing.Sha256, item.Hex, StringComparison.Ordinal);
                item.Code = same ? DuplicateEntry : NameConflict;
            }
            else if (firstFile.TryGetValue(item.Key, out var first))
            {
                item.Code = first.Size == item.Size && first.MTime == item.MTime && first.Hex == item.Hex ? DuplicateEntry : NameConflict;
            }
            else
            {
                firstFile[item.Key] = item;
                item.Store = true;
            }
        }

        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => !i.IsFile && i.Code is null))
        {
            stored.TryGetValue(new NormalizedKey(item.Key), out var existing);
            if (firstFile.ContainsKey(item.Key) || existing is { Kind: EntryKind.File }) { item.Result = IgnoredConflict; continue; }
            if (existing is { Kind: EntryKind.Deletion } || !deleted.Add(item.Key)) { item.Code = DuplicateEntry; continue; }
            if (mode == DeleteMode.Propagate) { item.Result = Accepted; item.Store = true; }
            else item.Result = IgnoredKeep;
        }
        return items;
    }

    /// <summary>
    /// Classification by the proof of possession (backup.md 2.4, Q71, ADR-0026): the same content already current in that path is
    /// <c>unchanged</c>; a Blob the owner already has is <c>link</c>; the rest is <c>upload</c> and is registered in Ingest.
    /// </summary>
    private async Task<Classification> ClassifyAsync(BackupRun run, IReadOnlyList<Item> files, CancellationToken ct)
    {
        var classes = new Dictionary<int, Classified>();
        var notFiles = new HashSet<int>();
        var linkable = new Dictionary<string, bool>(StringComparer.Ordinal);
        var grants = new List<UploadGrant>();
        var pending = new List<Item>();

        for (var from = 0; from < files.Count; from += LookupChunk)
        {
            var chunk = files.Skip(from).Take(LookupChunk).ToList();
            var current = await ingestion.GetCurrentFilesAsync(run.DeviceRootNodeId.Value, [.. chunk.Select(i => $"{i.Source!.Name}/{i.Path}")], ct);
            for (var n = 0; n < chunk.Count; n++)
            {
                var item = chunk[n];
                switch (current[n])
                {
                    case PathLookup.NotAFile:
                        notFiles.Add(item.Index);
                        continue;
                    case PathLookup.File f when string.Equals(f.Sha256, item.Hex, StringComparison.OrdinalIgnoreCase):
                        classes[item.Index] = new Classified(EntryClassification.Unchanged, null);
                        continue;
                }
                if (!linkable.TryGetValue(item.Hex, out var can))
                    linkable[item.Hex] = can = await ingestion.IsBlobLinkableAsync(item.Hex, run.UserId.Value, ct);
                if (can) classes[item.Index] = new Classified(EntryClassification.Link, null);
                else pending.Add(item);
            }
        }

        foreach (var item in pending)
        {
            var directory = string.Join('/', item.Segments.Take(item.Segments.Count - 1).Prepend(item.Source!.Name));
            grants.Add(new UploadGrant(item.EntryId.ToString(), run.Id.Value, run.DeviceId.Value, run.UserId.Value, run.DeviceRootNodeId.Value, directory,
                item.Segments[^1], $"{item.Source.Name}/{item.Path}", item.Hex, item.Size, item.MTime, null, item.Size));
        }

        var registered = new List<string>();
        if (grants.Count > 0)
        {
            var byKey = (await uploads.RegisterAsync(grants, false, ct)).ToDictionary(r => r.GrantKey, r => r.UploadId, StringComparer.Ordinal);
            foreach (var item in pending)
            {
                var upload = byKey[item.EntryId.ToString()];
                registered.Add(upload);
                classes[item.Index] = new Classified(EntryClassification.Upload, upload);
            }
        }
        return new Classification(classes, notFiles, registered);
    }

    /// <summary>Best effort: what is not cancelled here is cleaned by the reconciliation of the Run.</summary>
    private async Task CancelAsync(IReadOnlyCollection<string> uploadIds, CancellationToken ct)
    {
        if (uploadIds.Count == 0) return;
        try { await uploads.CancelUploadsAsync(uploadIds, NotStoredReason, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { }
    }
}
