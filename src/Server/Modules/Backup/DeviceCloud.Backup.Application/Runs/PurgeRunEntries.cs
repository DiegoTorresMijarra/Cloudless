using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>
/// Issue 0123 (backup.md 6.12): deletes the entries and the batches of the Runs that finished more than <c>RunEntryRetentionDays</c> ago, in batches of
/// <see cref="BatchSize"/> each in its own transaction. The report of the Run (<c>Stats</c> and its <c>RunIssue</c>) stays. Returns the entries removed.
/// </summary>
public sealed class PurgeRunEntries(IRunPlanRepository plans, IBackupSettings settings, TimeProvider clock)
{
    public const int BatchSize = 1000;

    public async Task<int> ExecuteAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().AddDays(-settings.Current.RunEntryRetentionDays);
        var total = 0;
        int removed;
        do
        {
            removed = await plans.PurgeEntriesAsync(cutoff, BatchSize, ct);
            total += removed;
        } while (removed >= BatchSize);
        return total;
    }
}
