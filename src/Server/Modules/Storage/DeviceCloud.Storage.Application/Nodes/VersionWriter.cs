using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>A Version was refused by a quota: its audit and its 100 % warning happen after the rollback (<see cref="VersionWriter.ReportRejectionAsync"/>).</summary>
internal sealed record QuotaRejection(UsageScope Scope, long UsedBytes, long QuotaBytes, long Size);

/// <summary>The first counter that did not fit. Thrown inside the transaction so that it is undone.</summary>
internal sealed class QuotaRejectedException(QuotaRejection rejection) : Exception("A quota would be exceeded.")
{
    public QuotaRejection Rejection { get; } = rejection;

    /// <summary><c>space</c> or <c>user</c>.</summary>
    public string ScopeName => VersionWriter.ScopeName(Rejection.Scope);
}

/// <summary>What <see cref="VersionWriter"/> leaves to publish after the commit.</summary>
/// <summary>The reservation a commit consumes: the user it belongs to and the bytes that come off it (the Space is that of the commit).</summary>
internal sealed record ReservationConsumption(UserId UserId, long Bytes);

internal sealed record WrittenVersion(IReadOnlyList<Guid> AncestorIds, IReadOnlyList<QuotaThresholdReached> Warnings);

/// <summary>
/// Steps 4 to 6 of storage.md 6.5 shared by <c>CommitVersion</c> and <c>RestoreVersion</c> (0058): lock the Blobs, charge the counters against the quotas
/// with the net delta of 2.6, and write the Version. Only inside a transaction, after the Node of the File is locked (the global order of 6.4).
/// </summary>
internal sealed class VersionWriter(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public static string ScopeName(UsageScope scope) => scope.Type == QuotaScope.Space ? "space" : "user";

    /// <summary>The effective policy of a File: the nearest override, else the one of its Space, else the default (storage.md 2.5).</summary>
    public async Task<VersioningPolicy> EffectivePolicyAsync(Node file, CancellationToken ct) =>
        await overrides.FindNearestAsync(file.Id, ct)
        ?? (await spaces.GetAsync(file.SpaceId, ct))?.Versioning
        ?? VersioningPolicy.Default;

    /// <summary>Locks the Blob of the Version and, with a replacement, the old one, in hash order. Returns the row of <paramref name="hash"/> (null if there is none).</summary>
    public async Task<BlobRecord?> LockBlobsAsync(BlobHash hash, FileVersion? replaced, CancellationToken ct)
    {
        var hashes = new List<BlobHash> { hash };
        if (replaced is not null)
            hashes.Add(replaced.BlobHash);
        return (await blobs.LockManyAsync(hashes, ct)).FirstOrDefault(b => b.Hash == hash);
    }

    /// <summary>
    /// Counters, then the Version (the old current one stops being current or goes before the new one is inserted: there is one current per File) and the
    /// references to the Blobs. Throws <see cref="QuotaRejectedException"/> when a counter does not fit.
    /// </summary>
    public async Task<WrittenVersion> WriteAsync(Node file, VersionAdmission admission, ReservationConsumption? consumption, CancellationToken ct)
    {
        var stored = admission.Stored!;
        var warnings = await ApplyUsageAsync(file.SpaceId, UsagePlan.ForAdmission(stored, admission.Replaced), stored.Size, consumption, ct);

        foreach (var demoted in admission.Demoted)
            await versions.UpdateAsync(demoted, ct);
        if (admission.Replaced is { } replaced)
        {
            await versions.DeleteAsync(replaced.Id, ct);
            await blobs.RemoveReferenceAsync(replaced.BlobHash, ct);
        }
        await versions.AddAsync(stored, ct);
        await blobs.AddReferenceAsync(stored.BlobHash, ct);

        return new WrittenVersion(admission.Replaced is null ? [] : await AncestorIdsAsync(file, ct), warnings);
    }

    /// <summary>The ancestors of the File, from its parent up to the root of the Space (<c>AncestorIds</c> of <see cref="FileVersionPurged"/>).</summary>
    public async Task<IReadOnlyList<Guid>> AncestorIdsAsync(Node file, CancellationToken ct) =>
        (await nodes.GetAncestorsAsync(file.Id, ct)).Where(a => a.Depth > 0).OrderBy(a => a.Depth).Select(a => a.Node.Id.Value).ToList();

    /// <summary>
    /// Applies the net change to the counters, Space first and then users by Id (the global order of storage.md 6.4), each against its
    /// quota in one conditional UPDATE. The first counter that does not fit throws <see cref="QuotaRejectedException"/>. Returns the 80 % and 100 %
    /// warnings crossed, to publish after the commit. A negative plan releases bytes and never fails.
    /// </summary>
    public Task<IReadOnlyList<QuotaThresholdReached>> ApplyUsageAsync(SpaceId spaceId, UsagePlan plan, long size, CancellationToken ct) =>
        ApplyUsageAsync(spaceId, plan, size, null, ct);

    /// <summary>
    /// As above, consuming a reservation (storage.md 6.5 step 6): in the Space counter and in the one of the reservation user, the consumed bytes come off
    /// <c>ReservedBytes</c> and only the excess over them has to fit. The counters of the plan and the reservation user must be locked already.
    /// </summary>
    public async Task<IReadOnlyList<QuotaThresholdReached>> ApplyUsageAsync(SpaceId spaceId, UsagePlan plan, long size, ReservationConsumption? consumption, CancellationToken ct)
    {
        var warnings = new List<QuotaThresholdReached>();
        var consumed = consumption?.Bytes ?? 0;
        var spaceScope = UsageScope.ForSpace(spaceId);
        if (plan.SpaceDeltaBytes != 0)
        {
            var quota = (await spaces.GetAsync(spaceId, ct))?.QuotaBytes;
            await ChargeAsync(spaceScope, plan.SpaceDeltaBytes, quota, size, consumed, warnings, ct);
        }
        else if (consumed > 0)
            await counters.AdjustReservedAsync(spaceScope, -consumed, ct);

        var userDeltas = plan.UserDeltas.Where(u => u.DeltaBytes != 0).ToDictionary(u => u.UserId);
        var users = userDeltas.Keys.ToList();
        if (consumption is not null && !userDeltas.ContainsKey(consumption.UserId))
            users.Add(consumption.UserId);
        foreach (var user in users.OrderBy(u => u.Value.ToString("D"), StringComparer.Ordinal))
        {
            var userConsumed = consumption is not null && consumption.UserId == user ? consumed : 0;
            if (!userDeltas.TryGetValue(user, out var delta))
            {
                if (userConsumed > 0)
                    await counters.AdjustReservedAsync(UsageScope.ForUser(user), -userConsumed, ct);
                continue;
            }
            var quota = (await userQuotas.GetAsync(user, ct))?.QuotaBytes;
            await ChargeAsync(UsageScope.ForUser(user), delta.DeltaBytes, quota, size, userConsumed, warnings, ct);
        }
        return warnings;
    }

    /// <summary>
    /// Locks the counters a commit will touch in the global order (Space, then users by Id) before the reservation row (storage.md 6.4, level 5 then 5 bis).
    /// </summary>
    public Task LockCountersAsync(SpaceId spaceId, UsagePlan plan, UserId reservationUser, CancellationToken ct)
    {
        var users = plan.UserDeltas.Where(u => u.DeltaBytes != 0).Select(u => u.UserId).Append(reservationUser).Distinct()
            .OrderBy(u => u.Value.ToString("D"), StringComparer.Ordinal);
        var scopes = new List<UsageScope> { UsageScope.ForSpace(spaceId) };
        scopes.AddRange(users.Select(UsageScope.ForUser));
        return counters.LockAsync(scopes, true, ct);
    }

    private async Task ChargeAsync(UsageScope scope, long delta, long? quota, long size, long consumed, List<QuotaThresholdReached> warnings, CancellationToken ct)
    {
        var change = consumed > 0 ? await counters.TryAddAsync(scope, delta, quota, consumed, ct) : await counters.TryAddAsync(scope, delta, quota, ct);
        if (change.Exceeded)
            throw new QuotaRejectedException(new QuotaRejection(scope, change.BeforeBytes, quota ?? 0, size));
        if (quota is not { } limit)
            return;
        var warned = (await counters.GetAsync(scope, ct)).WarnedThreshold;
        var evaluation = new UsageCounter(change.BeforeBytes, limit, warned).Evaluate(delta);
        if (evaluation.NewWarnedThreshold != warned)
            await counters.SetWarnedAsync(scope, evaluation.NewWarnedThreshold, ct);
        if (evaluation.ThresholdReached is { } percent)
            warnings.Add(new QuotaThresholdReached(ScopeName(scope), scope.Id, percent, change.AfterBytes, limit));
    }

    /// <summary>
    /// After the rollback: audits the rejection and stores the 100 % warning in its own transaction with a conditional update, so only the
    /// first rejection (or the one that did not find the counter warned) publishes it, even with concurrent rejections (storage.md 2.6).
    /// </summary>
    public async Task ReportRejectionAsync(CurrentPrincipal principal, QuotaRejection rejection, CancellationToken ct)
    {
        var scope = ScopeName(rejection.Scope);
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
                await events.PublishAsync(new QuotaThresholdReached(scope, rejection.Scope.Id, UsageCounter.FullPercent, rejection.UsedBytes, rejection.QuotaBytes), ct);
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

    /// <summary>The events every new Version publishes: <c>FileVersionCreated</c>, the purge of the Version it replaced and the quota warnings.</summary>
    public async Task PublishVersionEventsAsync(Node file, FileVersion stored, FileVersion? replaced, WrittenVersion written, CancellationToken ct)
    {
        await events.PublishAsync(new FileVersionCreated(stored.Id.Value, file.Id.Value, file.SpaceId.Value, stored.BlobHash.Value, stored.Size,
            stored.IsCurrent, stored.UploadedByUserId.Value), ct);
        if (replaced is not null)
            await events.PublishAsync(new FileVersionPurged(replaced.Id.Value, file.Id.Value, file.SpaceId.Value, replaced.BlobHash.Value,
                FilePurgeReason.Replaced, written.AncestorIds, file.Name.Value, replaced.IsCurrent), ct);
        foreach (var warning in written.Warnings)
            await events.PublishAsync(warning, ct);
    }
}
