using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Ingest.Contracts;
using Domain = DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>
/// Issue 0118 (backup.md 6.7 and 6.13): records the result of an upload when Ingest publishes it. The handlers are idempotent (the event is delivered after the
/// commit, with no outbox, so it can arrive twice) and they never touch <see cref="BackupRunEntry.Attempts"/>: only a replan counts attempts.
/// </summary>
public sealed class UploadResultHandlers(IRunPlanRepository plan, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IBackupSettings settings, TimeProvider clock)
    : IIngestEventHandler<UploadCommitted>, IIngestEventHandler<UploadFailed>
{
    /// <summary>The literal of the Ingest failure code (the Ingest domain is not visible from Backup).</summary>
    internal const string HashMismatchCode = "hash_mismatch";

    public async Task HandleAsync(UploadCommitted @event, CancellationToken ct)
    {
        if (@event.Kind != IngestUploadKind.Backup) return; // the browser uploads belong to no Ejecución (ingest.md 12.1)
        var found = await plan.FindByUploadIdAsync(new Domain.UploadId(@event.UploadId), ct);
        if (found is null) return;
        var now = clock.GetUtcNow();
        await unitOfWork.ExecuteAsync(async innerCt =>
        {
            var run = await runs.LockAsync(found.RunId, innerCt);
            var entry = await plan.GetEntryAsync(found.RunId, found.EntryId, innerCt);
            if (run is null || entry is null || entry.UploadId != new Domain.UploadId(@event.UploadId) || entry.State == EntryState.Uploaded) return false;

            entry.State = EntryState.Uploaded;
            entry.ErrorCode = null;
            entry.VersionId = @event.VersionId ?? entry.VersionId;
            if (@event.NodeId != Guid.Empty) entry.NodeId = new Domain.NodeId(@event.NodeId);
            entry.UpdatedAt = now;
            await plan.UpdateEntriesAsync([entry], innerCt);

            if (run.IsTerminal) run.AddStat("lateCommits");
            else
            {
                if (@event.Result == "unchanged") run.AddStat("unchanged");
                else { run.AddStat("uploaded"); run.AddStat("uploadedBytes", @event.Size); }
                run.TouchActivity(now);
            }
            await runs.UpdateAsync(run, innerCt);
            return true;
        }, ct);
    }

    public async Task HandleAsync(UploadFailed @event, CancellationToken ct)
    {
        if (@event.Kind != IngestUploadKind.Backup) return; // the browser uploads belong to no Ejecución (ingest.md 12.1)
        var found = await plan.FindByUploadIdAsync(new Domain.UploadId(@event.UploadId), ct);
        if (found is null) return;
        var now = clock.GetUtcNow();
        await unitOfWork.ExecuteAsync(async innerCt =>
        {
            var run = await runs.LockAsync(found.RunId, innerCt);
            var entry = await plan.GetEntryAsync(found.RunId, found.EntryId, innerCt);
            if (run is null || run.IsTerminal || entry is null || entry.UploadId != new Domain.UploadId(@event.UploadId)) return false;
            if (entry.State is EntryState.Uploaded or EntryState.HashMismatch or EntryState.Failed or EntryState.Skipped) return false;

            var mismatch = @event.Code == HashMismatchCode;
            entry.State = mismatch ? EntryState.HashMismatch : EntryState.Failed;
            entry.ErrorCode = @event.Code;
            entry.UpdatedAt = now;
            await plan.UpdateEntriesAsync([entry], innerCt);
            if (!mismatch)
            {
                run.AddStat("errorsByCode", @event.Code);
                await plan.AddIssuesAsync(run.Id, [new RunIssue
                {
                    RunId = run.Id, SourceName = entry.SourceName, RelativePath = entry.RelativePath, Code = @event.Code, Severity = IssueSeverity.Error, At = now,
                }], settings.Current.RunIssueListMax, innerCt);
            }
            run.TouchActivity(now);
            await runs.UpdateAsync(run, innerCt);
            return true;
        }, ct);
    }
}
