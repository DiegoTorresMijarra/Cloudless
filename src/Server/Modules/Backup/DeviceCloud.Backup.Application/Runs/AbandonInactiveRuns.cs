using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What an <see cref="AbandonInactiveRuns"/> pass did.</summary>
public sealed record AbandonRunsResult(int Examined, int Inactive, int MaxDuration, int Errors);

/// <summary>
/// Issue 0123 (backup.md 6.12): ends the active Runs that stopped progressing (<c>inactive</c>) or that exceeded <c>MaxRunDuration</c> (<c>max_duration</c>,
/// which wins when both apply). Progress is the latest of the Run's own activity (batches, results, replans: never reads, Q82) and the last activity of its
/// uploads in Ingest, so a long upload keeps the Run alive. Each Run ends through <see cref="RunTerminator"/> (idempotent); one that fails is counted and
/// the pass goes on.
/// </summary>
public sealed class AbandonInactiveRuns(IBackupRunRepository runs, IIngestQueries ingest, IBackupSettings settings, RunTerminator terminator, TimeProvider clock)
{
    public async Task<AbandonRunsResult> ExecuteAsync(CancellationToken ct)
    {
        var current = settings.Current;
        var now = clock.GetUtcNow();
        var active = new List<(Guid Id, DateTimeOffset StartedAt, DateTimeOffset LastActivity)>();
        await foreach (var run in runs.ListActiveDevicesRunsAsync(ct).WithCancellation(ct))
            active.Add((run.Id.Value, run.StartedAt, run.LastActivityAt));

        int inactive = 0, maxDuration = 0, errors = 0;
        foreach (var (id, startedAt, lastActivity) in active)
        {
            try
            {
                string? reason = null;
                DateTimeOffset? uploads = null;
                if (now - startedAt >= current.MaxRunDuration)
                    reason = EndReasons.MaxDuration;
                else
                {
                    var progress = lastActivity;
                    if (now - progress >= current.RunInactivityTimeout)
                    {
                        // Only a Run that looks idle needs the question to Ingest.
                        if (await ingest.GetLastActivityAsync(id, ct) is { } last) { uploads = last; if (last > progress) progress = last; }
                        if (now - progress >= current.RunInactivityTimeout) reason = EndReasons.Inactive;
                    }
                }
                if (reason is null) continue;
                // The decision was taken on a read without the lock: it is taken again on the locked Run, which may have made progress since.
                var uploadsAt = uploads;
                var endReason = reason;
                bool StillApplies(BackupRun locked) => endReason == EndReasons.MaxDuration
                    ? now - locked.StartedAt >= current.MaxRunDuration
                    : now - (uploadsAt > locked.LastActivityAt ? uploadsAt.Value : locked.LastActivityAt) >= current.RunInactivityTimeout;
                if (!await terminator.TerminateAsync(id, reason, AuditPrincipal.System, null, ct, stillApplies: StillApplies)) continue;
                if (reason == EndReasons.MaxDuration) maxDuration++; else inactive++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errors++;
            }
        }
        return new AbandonRunsResult(active.Count, inactive, maxDuration, errors);
    }
}
