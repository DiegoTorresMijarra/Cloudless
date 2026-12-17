using System.Globalization;
using System.Text.RegularExpressions;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>The body of <c>POST /api/backup/runs/{id}/replans</c> (protocolo-backup.md 4.10).</summary>
public sealed record ReplanCommand(Guid EntryId, long Size, string? Mtime, string? Sha256);

/// <summary>The new classification: <c>unchanged</c>, <c>link</c>, <c>upload</c> (with its <c>UploadId</c>) or <c>skipped</c> (with <c>Code</c>).</summary>
public sealed record ReplanResult(string Result, string? UploadId = null, string? Code = null);

/// <summary>
/// Issue 0118 (backup.md 6.8, protocolo-backup.md 4.10): after a <c>hash_mismatch</c> the Device re-reads the file and sends its new size, mtime and hash. The
/// entry is reclassified as unchanged, link or upload, or skipped as <c>file_changing</c> when the attempts run out. Idempotent with the same body.
/// </summary>
public sealed partial class ReplanEntry(JobSupport support, IBackupRunRepository runs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork, IStorageIngestion ingestion,
    IIngestUploads uploads, IIngestQueries ingestQueries, IBackupLimits limits, ReservationExtender extender)
{
    private const string FileChanging = "file_changing";

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?Z$")]
    private static partial Regex MTimePattern();

    [GeneratedRegex("^sha256:[0-9a-f]{64}$")]
    private static partial Regex HashPattern();

    public async Task<JobOutcome<ReplanResult>> ExecuteAsync(CurrentPrincipal principal, Guid runId, ReplanCommand command, string? sourceAddress, CancellationToken ct)
    {
        var (run, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.replans", sourceAddress, ct);
        if (run is null) return JobOutcome.Fail<ReplanResult>(code!);

        if (command.Size < 0 || command.Size > limits.MaxFileBytes || command.Sha256 is null || !HashPattern().IsMatch(command.Sha256) || command.Mtime is null
            || !MTimePattern().IsMatch(command.Mtime)
            || !DateTimeOffset.TryParse(command.Mtime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var mtime))
            return JobOutcome.Fail<ReplanResult>(JobErrorCodes.InvalidRequest);
        var hex = command.Sha256["sha256:".Length..];
        if (run.IsTerminal) return JobOutcome.Fail<ReplanResult>(JobErrorCodes.RunNotActive);

        var entry = await plan.GetEntryAsync(run.Id, new EntryId(command.EntryId), ct);
        if (entry is null || entry.Kind != EntryKind.File) return JobOutcome.Fail<ReplanResult>(JobErrorCodes.EntryNotFound);

        var replan = await DecideAsync(entry, hex, command.Size, mtime, ct);
        if (replan.Replay is not null) return JobOutcome.Ok(replan.Replay);
        if (!replan.Replannable) return JobOutcome.Fail<ReplanResult>(JobErrorCodes.EntryNotReplannable);

        var attempt = entry.Attempts + 1;
        var skip = attempt >= support.Settings.HashMismatchMaxAttempts;
        var directory = "";
        var name = "";
        EntryClassification? classification = null;
        Guid? nodeId = null, versionId = null;
        string? uploadId = null;

        if (!skip)
        {
            var segments = entry.RelativePath.Split('/');
            directory = string.Join('/', segments.SkipLast(1).Prepend(entry.SourceName));
            name = segments[^1];
            (classification, nodeId, versionId) = await TryResolveAsync(principal, run, entry, directory, name, hex, command.Size, mtime, ct);
            if (classification is null)
            {
                var grant = new UploadGrant(entry.EntryId.Value + ":" + attempt, run.Id.Value, run.DeviceId.Value, run.UserId.Value, run.DeviceRootNodeId.Value, directory, name,
                    $"{entry.SourceName}/{entry.RelativePath}", hex, command.Size, mtime, run.QuotaReservationId, entry.ReservedShareBytes);
                var registered = await uploads.RegisterAsync([grant], true, ct);
                uploadId = registered[0].UploadId;
                classification = EntryClassification.Upload;
            }
        }

        var now = support.Now;
        var outcome = await unitOfWork.ExecuteAsync(async innerCt =>
        {
            var current = await runs.LockAsync(run.Id, innerCt);
            if (current is null || current.IsTerminal) return JobOutcome.Fail<ReplanResult>(JobErrorCodes.RunNotActive);
            var fresh = await plan.GetEntryAsync(run.Id, entry.EntryId, innerCt);
            if (fresh is null) return JobOutcome.Fail<ReplanResult>(JobErrorCodes.EntryNotFound);
            // A concurrent request with the same body won the race: answer what it stored.
            if (fresh.Attempts != entry.Attempts)
            {
                var again = await DecideAsync(fresh, hex, command.Size, mtime, innerCt);
                return again.Replay is not null ? JobOutcome.Ok(again.Replay) : JobOutcome.Fail<ReplanResult>(JobErrorCodes.EntryNotReplannable);
            }

            fresh.Attempts = attempt;
            fresh.Size = command.Size;
            fresh.SourceMTime = mtime;
            fresh.Sha256 = hex;
            fresh.UpdatedAt = now;
            ReplanResult result;
            if (skip)
            {
                fresh.State = EntryState.Skipped;
                fresh.ErrorCode = FileChanging;
                fresh.UploadId = null;
                current.AddStat("skippedChanging");
                current.AddStat("warningsByCode", FileChanging);
                await plan.AddIssuesAsync(run.Id, [new RunIssue
                {
                    RunId = run.Id, SourceName = fresh.SourceName, RelativePath = fresh.RelativePath, Code = FileChanging, Severity = IssueSeverity.Warning, At = now,
                }], support.Settings.RunIssueListMax, innerCt);
                result = new ReplanResult("skipped", null, FileChanging);
            }
            else
            {
                fresh.Classification = classification;
                fresh.ErrorCode = null;
                switch (classification)
                {
                    case EntryClassification.Unchanged:
                        fresh.State = EntryState.Unchanged;
                        fresh.UploadId = null;
                        result = new ReplanResult("unchanged");
                        break;
                    case EntryClassification.Link:
                        fresh.State = EntryState.Linked;
                        fresh.UploadId = null;
                        if (nodeId is not null) fresh.NodeId = new NodeId(nodeId.Value);
                        fresh.VersionId = versionId ?? fresh.VersionId;
                        result = new ReplanResult("link");
                        break;
                    default:
                        fresh.State = EntryState.Planned;
                        fresh.UploadId = new UploadId(uploadId!);
                        result = new ReplanResult("upload", uploadId);
                        break;
                }
            }
            await plan.UpdateEntriesAsync([fresh], innerCt);
            current.TouchActivity(now);
            await runs.UpdateAsync(current, innerCt);
            return JobOutcome.Ok(result);
        }, ct);
        if (outcome.IsOk && !await extender.ExtendAsync(run.Id.Value, run.QuotaReservationId, JobSupport.ActorOf(principal), sourceAddress, ct))
            return JobOutcome.Fail<ReplanResult>(JobErrorCodes.RunNotActive);
        return outcome;
    }

    private sealed record Decision(bool Replannable, ReplanResult? Replay);

    /// <summary>Whether the entry may be replanned now, or the answer of an earlier replan with the same body.</summary>
    private async Task<Decision> DecideAsync(BackupRunEntry entry, string hex, long size, DateTimeOffset mtime, CancellationToken ct)
    {
        if (entry.State == EntryState.HashMismatch) return new Decision(true, null);

        // The event may have been lost (it is delivered in process, with no outbox): Ingest is the source of truth.
        if (entry.State is EntryState.Planned or EntryState.Uploading && entry.UploadId is { } upload)
        {
            var status = await ingestQueries.GetAsync(upload.Value, ct);
            if (status?.FailureCode == "hash_mismatch") return new Decision(true, null);
        }

        var same = entry.Attempts > 0 && entry.Sha256 == hex && entry.Size == size && entry.SourceMTime == mtime;
        if (!same) return new Decision(false, null);
        if (entry.State == EntryState.Skipped && entry.ErrorCode == FileChanging) return new Decision(false, new ReplanResult("skipped", null, FileChanging));
        if (entry.Classification == EntryClassification.Unchanged && entry.State == EntryState.Unchanged) return new Decision(false, new ReplanResult("unchanged"));
        if (entry.Classification == EntryClassification.Link && entry.State == EntryState.Linked) return new Decision(false, new ReplanResult("link"));
        if (entry.Classification == EntryClassification.Upload && entry.UploadId is { } id) return new Decision(false, new ReplanResult("upload", id.Value));
        return new Decision(false, null);
    }

    /// <summary>Unchanged or link when the server already has the content; null when the bytes must be uploaded (also when a link cannot be made).</summary>
    private async Task<(EntryClassification?, Guid? NodeId, Guid? VersionId)> TryResolveAsync(CurrentPrincipal principal, BackupRun run, BackupRunEntry entry, string directory,
        string name, string hex, long size, DateTimeOffset mtime, CancellationToken ct)
    {
        var path = $"{entry.SourceName}/{entry.RelativePath}";
        var lookup = await ingestion.GetCurrentFilesAsync(run.DeviceRootNodeId.Value, [path], ct);
        if (lookup.Count > 0 && lookup[0] is PathLookup.File file && string.Equals(file.Sha256, hex, StringComparison.OrdinalIgnoreCase))
            return (EntryClassification.Unchanged, null, null);

        if (!await ingestion.IsBlobLinkableAsync(hex, run.UserId.Value, ct)) return (null, null, null);
        var folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, directory, ct);
        if (folder is not FolderResult.Ok ok) return (null, null, null);
        var request = new CommitVersionRequest(ok.FolderNodeId, name, hex, size, mtime, run.DeviceId.Value, run.QuotaReservationId, entry.ReservedShareBytes);
        return await ingestion.CommitVersionAsync(principal, request, ct) switch
        {
            CommitVersionResult.Created created => (EntryClassification.Link, created.NodeId, created.VersionId),
            CommitVersionResult.Unchanged or CommitVersionResult.Superseded => (EntryClassification.Link, null, null),
            _ => (null, null, null),
        };
    }
}
