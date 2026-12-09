using System.Globalization;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>The interval of the retention job; a type of Application because the Jobs project cannot use Application ports.</summary>
public sealed class PurgeExpiredAuditSchedule(AuditRetentionSettings settings)
{
    public TimeSpan Interval => settings.RetentionInterval;
}

/// <summary>
/// Deletes, in batches, the entries whose <c>LastAt</c> is older than <c>now - RetentionDays</c> (authorization.md 8.5, issue 0098) and records
/// <see cref="AuditAuditActions.RetentionApplied"/> with the count when something was deleted.
/// </summary>
public sealed class PurgeExpiredAudit(IAuditMaintenance maintenance, IAuditLog audit, AuditRetentionSettings settings, TimeProvider time)
{
    public int BatchSize { get; init; } = 5000;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var cutoff = now.AddDays(-settings.RetentionDays);
        var deleted = 0;
        while (true)
        {
            var batch = await maintenance.DeleteExpiredBatchAsync(cutoff, BatchSize, ct);
            deleted += batch;
            if (batch < BatchSize)
                break;
        }

        if (deleted > 0)
            await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.System, AuditAuditActions.RetentionApplied, AuditOutcome.Succeeded, null, null,
                new Dictionary<string, string>
                {
                    ["deleted"] = deleted.ToString(CultureInfo.InvariantCulture),
                    ["retentionDays"] = settings.RetentionDays.ToString(CultureInfo.InvariantCulture),
                }, null), ct);
        return deleted;
    }
}
