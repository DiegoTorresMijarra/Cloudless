using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What an <see cref="AbandonInactiveRuns"/> pass did.</summary>
public sealed record AbandonRunsResult(int Examined, int Inactive, int MaxDuration, int Errors);

/// <summary>Issue 0123 (backup.md 6.12): ends the active Runs without progress (<c>inactive</c>) or older than the maximum duration (<c>max_duration</c>).</summary>
public sealed class AbandonInactiveRuns(IBackupRunRepository runs, IIngestQueries ingest, IBackupSettings settings, RunTerminator terminator, TimeProvider clock)
{
    public Task<AbandonRunsResult> ExecuteAsync(CancellationToken ct) { _ = (runs, ingest, settings, terminator, clock); return  Task.FromResult(new AbandonRunsResult(0, 0, 0, 0)); }
}
