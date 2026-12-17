using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>What a <see cref="DetectOverdueJobs"/> pass did.</summary>
public sealed record DetectOverdueResult(int Examined, int Marked, int Errors);

/// <summary>
/// Issue 0125 (backup.md 6.9 and 6.12, Q78): marks the active Jobs of Active Devices that have gone more than <c>OverdueFactor</c> nominal
/// intervals without a correct Run, and publishes <c>BackupJobOverdue</c> once per episode.
/// </summary>
public sealed class DetectOverdueJobs(IBackupJobRepository jobs, IBackupUnitOfWork uow, IBackupDeviceLock deviceLock, IIdentityQueries identity,
    IBackupEventPublisher events, IBackupSettings settings, TimeProvider clock)
{
    public async Task<DetectOverdueResult> ExecuteAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var factor = settings.Current.OverdueFactor;
        var candidates = new List<BackupJob>();
        await foreach (var job in jobs.ListOverdueCandidatesAsync(now, ct)) candidates.Add(job);

        int examined = 0, marked = 0, errors = 0;
        foreach (var device in candidates.GroupBy(j => j.DeviceId))
        {
            ct.ThrowIfCancellationRequested();
            var overdue = device.Where(j => j.OverdueSince is null && j.IsOverdue(now, factor)).ToList();
            examined += device.Count();
            if (overdue.Count == 0) continue;
            try
            {
                var summary = await identity.GetDeviceSummaryAsync(device.Key.Value, ct);
                if (summary is not { Status: IdentityDeviceStatus.Active }) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { errors += overdue.Count; continue; }

            foreach (var candidate in overdue)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var job = await uow.ExecuteAsync(async token =>
                    {
                        await deviceLock.AcquireAsync(candidate.DeviceId, token);
                        var current = await jobs.GetAsync(candidate.Id, token);
                        if (current is null || current.IsDeleted || !current.Enabled || current.OverdueSince is not null || !current.IsOverdue(now, factor)) return null;
                        current.MarkOverdue(now);
                        await jobs.UpdateAsync(current, token);
                        return current;
                    }, ct);
                    if (job is null) continue;
                    marked++;
                    await events.PublishAsync(new BackupJobOverdue(job.Id.Value, job.DeviceId.Value, job.OwnerUserId.Value, job.LastSuccessfulRunAt, now), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { errors++; }
            }
        }
        return new DetectOverdueResult(examined, marked, errors);
    }
}
