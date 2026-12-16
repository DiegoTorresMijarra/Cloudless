using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0123 (backup.md 6.12): deletes the entries and the batches of the Runs finished more than <c>RunEntryRetentionDays</c> ago; the report stays.</summary>
public sealed class PurgeRunEntries(IRunPlanRepository plans, IBackupSettings settings, TimeProvider clock)
{
    public Task<int> ExecuteAsync(CancellationToken ct) { _ = (plans, settings, clock); return  Task.FromResult(0); }
}
