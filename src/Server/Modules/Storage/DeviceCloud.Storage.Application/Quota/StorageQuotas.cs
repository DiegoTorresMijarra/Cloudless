using DeviceCloud.Authorization.Contracts;
using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using IdentityRole = DeviceCloud.Identity.Contracts.GlobalRole;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using UserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Storage.Application.Quota;

/// <summary>A Space owned by the user with its usage (storage.md 9.3). <c>Kind</c> is <c>personal</c> or <c>shared</c>.</summary>
public sealed record SpaceStorageView(Guid Id, string Name, string Kind, long UsedBytes, long? QuotaBytes, long ReservedBytes = 0);

/// <summary>Usage of a user against their quota (storage.md 9.3). <c>Percent</c> is capped at 100 (usage can exceed a lowered quota) and is null without a quota.</summary>
public sealed record UserStorageView(Guid UserId, long UsedBytes, long? QuotaBytes, double? Percent, IReadOnlyList<SpaceStorageView> Spaces, long ReservedBytes = 0)
{
    public static UserStorageView From(UserStorageSummary s) => new(s.UserId, s.UsedBytes, s.QuotaBytes, PercentOf(s.UsedBytes, s.QuotaBytes),
        s.Spaces.Select(x => new SpaceStorageView(x.Id, x.Name, x.Kind, x.UsedBytes, x.QuotaBytes, x.ReservedBytes)).ToList(), s.ReservedBytes);

    private static double? PercentOf(long used, long? quota) => quota switch
    {
        null => null,
        0 => used == 0 ? 0 : 100,
        var q => Math.Min(100, Math.Round(used * 100.0 / q.Value, 2)),
    };
}

/// <summary>Counters examined by <see cref="StorageQuotas.RecomputeUsageAsync"/>, how many had drifted and how many could not be recalculated.</summary>
public sealed record RecomputeUsageResult(int Scopes, int Corrected, int Failed);

/// <summary>
/// Usage and quotas of users (issue 0056, storage.md 2.6 and 9.3): <c>GetMyStorage</c>, <c>GetUserStorage</c>, <c>SetUserQuota</c> and
/// <c>RecomputeUsage</c>. The user operations are global (they do not depend on a Node) and follow <see cref="StorageAdministrationPolicy"/>,
/// auditing every denial; failures are <see cref="SpaceException"/>, the same type the Space use cases raise, so the adapters map one type.
/// </summary>
public sealed class StorageQuotas(
    IStorageQueries queries,
    IUserQuotaRepository userQuotas,
    IUsageCounterStore usage,
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    StorageAdministrationGate gate,
    IAuditLog audit,
    TimeProvider time,
    IAuthorizationQueries authorization)
{
    public const string UserNotFound = "user_not_found";

    /// <summary>
    /// Any principal sees the totals of its own user (the trash counts, storage.md 2.6). A scoped credential (Q152) sees only the own Spaces
    /// whose root it can read, the rule of <c>SpaceUseCases.ListAsync</c>; filtering is not a denied access, so nothing is audited.
    /// </summary>
    public async Task<UserStorageView> GetMyStorageAsync(CurrentPrincipal principal, CancellationToken ct)
    {
        if (await DeviceSessionRefusal.CheckAsync(audit, time, principal, null, ct) is { } refused)
            throw new Nodes.NodeException(refused);
        var view = UserStorageView.From(await queries.GetUserStorageSummaryAsync(principal.UserId, ct));

        // Fails closed: only the PWA Session of the user is unscoped, whatever the principal says about its scope.
        if (principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa })
            return view;

        var owned = await spaces.ListAsync(new SpaceQuery(new UserId(principal.UserId), SpaceState.Active, null), ct);
        var decisions = await authorization.AuthorizeManyAsync(principal, NodeActions.Read, owned.Select(s => s.RootNodeId.Value).ToList(), ct);
        var readable = owned.Where(s => decisions.GetValueOrDefault(s.RootNodeId.Value) is AuthorizationDecision.Allowed)
            .Select(s => s.Id.Value).ToHashSet();
        return view with { Spaces = view.Spaces.Where(s => readable.Contains(s.Id)).ToList() };
    }

    public Task<UserStorageView> GetUserStorageAsync(CurrentPrincipal principal, Guid userId, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            await RequireManageableAsync(principal, userId, "user_storage", sourceAddress, ct);
            return UserStorageView.From(await queries.GetUserStorageSummaryAsync(userId, ct));
        });

    /// <param name="quotaBytes">Null removes the limit. A quota below the current usage is accepted: it only blocks new Versions (storage.md 2.6).</param>
    public Task SetUserQuotaAsync(CurrentPrincipal principal, Guid userId, long? quotaBytes, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            await RequireManageableAsync(principal, userId, "user_quota", sourceAddress, ct);
            if (quotaBytes is < 0)
                throw new StorageDomainException(StorageErrorCodes.InvalidQuota, "A quota is zero or more bytes, or null for no limit.");

            var user = new UserId(userId);
            var previous = await unitOfWork.ExecuteAsync(async token =>
            {
                var before = (await userQuotas.GetForUpdateAsync(user, token))?.QuotaBytes;
                await userQuotas.SetAsync(new UserQuota(user, quotaBytes), token);
                return before;
            }, ct);
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.QuotaChanged,
                AuditOutcome.Succeeded, null, userId,
                new Dictionary<string, string>
                {
                    ["scope"] = "user",
                    ["previousQuotaBytes"] = previous?.ToString(CultureInfo.InvariantCulture) ?? "none",
                    ["quotaBytes"] = quotaBytes?.ToString(CultureInfo.InvariantCulture) ?? "none",
                }, sourceAddress), ct);
            return 0;
        });

    /// <summary>
    /// Recalculates every counter from the real sum of <c>FileVersion.Size</c> (storage.md 2.6, 6.6) and audits each drift it corrects as
    /// <c>storage.usage.drift_corrected</c> by the system. Scheduling is issue 0060.
    /// </summary>
    public async Task<RecomputeUsageResult> RecomputeUsageAsync(CancellationToken ct)
    {
        var scopes = await usage.ListScopesAsync(ct);
        var corrected = 0;
        var failed = 0;
        foreach (var scope in scopes)
        {
            try
            {
                // One unit of work per counter (it retries 40P01 and 40001): a failing counter must not undo or stop the others.
                var (drift, reservedDrift) = await unitOfWork.ExecuteAsync(async token =>
                {
                    var drift = await usage.RecomputeAsync(scope, token);
                    var reservedDrift = await usage.RecomputeReservedAsync(scope, token);
                    await AlignWarnedThresholdAsync(scope, token);
                    return (drift, reservedDrift);
                }, ct);
                if (drift == 0 && reservedDrift == 0)
                    continue;
                corrected++;
                await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.UsageDriftCorrected, AuditOutcome.Succeeded,
                    null, scope.Id, ScopeDetails(scope, ("driftBytes", drift.ToString(CultureInfo.InvariantCulture)),
                        ("reservedDriftBytes", reservedDrift.ToString(CultureInfo.InvariantCulture))), null), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed++;
                await TryRecordFailureAsync(scope, e, ct);
            }
        }
        return new RecomputeUsageResult(scopes.Count, corrected, failed);
    }

    /// <summary>After a correction the threshold already warned is set to the level the real usage is at (null without a quota), so a stale 100 does not hide the next warning.</summary>
    private async Task AlignWarnedThresholdAsync(UsageScope scope, CancellationToken ct)
    {
        long? quota = scope.Type == QuotaScope.Space
            ? (await spaces.GetAsync(new SpaceId(scope.Id), ct))?.QuotaBytes
            : (await userQuotas.GetAsync(new UserId(scope.Id), ct))?.QuotaBytes;
        var snapshot = await usage.GetAsync(scope, ct);
        var level = new UsageCounter(snapshot.UsedBytes, quota, snapshot.WarnedThreshold).Level;
        if (level != snapshot.WarnedThreshold)
            await usage.SetWarnedAsync(scope, level, ct);
    }

    private async Task TryRecordFailureAsync(UsageScope scope, Exception error, CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.UsageRecomputeFailed, AuditOutcome.Failed,
                null, scope.Id, ScopeDetails(scope, ("error", error.GetType().Name)), null), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing else can report it: the next pass tries the counter again.
        }
    }

    private static Dictionary<string, string> ScopeDetails(UsageScope scope, params (string Key, string Value)[] extras) => Details(scope, extras);

    private static Dictionary<string, string> Details(UsageScope scope, (string Key, string Value)[] extras)
    {
        var d = new Dictionary<string, string> { ["scopeType"] = scope.Type.ToString().ToLowerInvariant() };
        foreach (var (k, v) in extras)
            d[k] = v;
        return d;
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Role and session first, then the scope over the user (issue 0081): an admin gets <c>user_not_manageable</c> for a user that does not exist
    /// as for one not assigned to them, so the endpoint cannot be used to enumerate users. The superadmin then gets <c>user_not_found</c>.
    /// </summary>
    private async Task RequireManageableAsync(CurrentPrincipal principal, Guid userId, string operation, string? sourceAddress, CancellationToken ct)
    {
        await DenyUnlessAsync(gate.ForRole(principal), principal, userId, operation, sourceAddress, ct);
        await DenyUnlessAsync(await gate.ForUserAsync(principal, userId, ct), principal, userId, operation, sourceAddress, ct);
        _ = await identity.GetUserSummaryAsync(userId, ct) ?? throw new StorageDomainException(UserNotFound, "The user does not exist.");
    }

    private async Task DenyUnlessAsync(ManagementDecision decision, CurrentPrincipal principal, Guid targetId, string operation, string? sourceAddress, CancellationToken ct)
    {
        if (decision == ManagementDecision.Allowed)
            return;
        var code = StorageAdministrationPolicy.ErrorCode(decision, forSpace: false);
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
            AuditOutcome.Denied, null, targetId, new Dictionary<string, string> { ["operation"] = operation, ["error"] = code }, sourceAddress), ct);
        throw new StorageDomainException(code, "The principal cannot manage this user.");
    }

    private static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (StorageDomainException e)
        {
            throw new SpaceException(e.Code, e.Message);
        }
    }
}
