using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>What is left of a write refused by a quota once its transaction is rolled back: the audit and the 100 % warning.</summary>
internal sealed class QuotaRejectionReport(IAuditLog audit, IStorageUnitOfWork unitOfWork, IUsageCounterStore counters, IStorageEventPublisher events, TimeProvider time)
{
    /// <summary>
    /// After the rollback: audits the rejection and stores the 100 % warning in its own transaction with a conditional update, so only the
    /// first rejection (or the one that did not find the counter warned) publishes it, even with concurrent rejections (storage.md 2.6).
    /// </summary>
    public async Task ReportAsync(CurrentPrincipal principal, QuotaRejection rejection, CancellationToken ct)
    {
        var scope = rejection.Scope.Type == QuotaScope.Space ? "space" : "user";
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.QuotaExceeded,
                AuditOutcome.Denied, null, rejection.Scope.Id, new Dictionary<string, string>
                {
                    ["scope"] = scope,
                    ["usedBytes"] = rejection.UsedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["quotaBytes"] = rejection.QuotaBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["size"] = rejection.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }, null), ct);
            var first = await unitOfWork.ExecuteAsync(token => counters.SetWarnedAsync(rejection.Scope, UsageCounter.FullPercent, token), ct);
            if (first)
                await events.PublishAsync(new QuotaThresholdReached(scope, rejection.Scope.Id, UsageCounter.FullPercent, rejection.UsedBytes, rejection.QuotaBytes), CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The Version was already refused and undone: whatever fails here (the audit, the transaction of the warning, a subscriber) must
            // not turn the answer into an error. The next rejection stores the warning again. The failure is left in the audit, best effort.
            await TryRecordWarningFailureAsync(rejection, scope, e);
        }
    }

    private async Task TryRecordWarningFailureAsync(QuotaRejection rejection, string scope, Exception error)
    {
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.QuotaWarningFailed, AuditOutcome.Failed,
                null, rejection.Scope.Id, new Dictionary<string, string> { ["scope"] = scope, ["error"] = error.GetType().Name }, null), CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing else can report it.
        }
    }
}
