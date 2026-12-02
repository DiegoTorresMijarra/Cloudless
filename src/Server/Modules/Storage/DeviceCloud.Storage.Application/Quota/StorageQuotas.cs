using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using IdentityRole = DeviceCloud.Identity.Contracts.GlobalRole;

namespace DeviceCloud.Storage.Application;

/// <summary>A Space owned by the user with its usage (storage.md 9.3). <c>Kind</c> is <c>personal</c> or <c>shared</c>.</summary>
public sealed record SpaceStorageView(Guid Id, string Name, string Kind, long UsedBytes, long? QuotaBytes);

/// <summary>Usage of a user against their quota (storage.md 9.3). <c>Percent</c> is capped at 100 (usage can exceed a lowered quota) and is null without a quota.</summary>
public sealed record UserStorageView(Guid UserId, long UsedBytes, long? QuotaBytes, double? Percent, IReadOnlyList<SpaceStorageView> Spaces)
{
    public static UserStorageView From(UserStorageSummary s) => new(s.UserId, s.UsedBytes, s.QuotaBytes, PercentOf(s.UsedBytes, s.QuotaBytes),
        s.Spaces.Select(x => new SpaceStorageView(x.Id, x.Name, x.Kind, x.UsedBytes, x.QuotaBytes)).ToList());

    private static double? PercentOf(long used, long? quota) => quota switch
    {
        null => null,
        0 => used == 0 ? 0 : 100,
        var q => Math.Min(100, Math.Round(used * 100.0 / q.Value, 2)),
    };
}

/// <summary>Counters examined by <see cref="StorageQuotas.RecomputeUsageAsync"/> and how many of them had drifted.</summary>
public sealed record RecomputeUsageResult(int Scopes, int Corrected);

/// <summary>
/// Usage and quotas of users (issue 0056, storage.md 2.6 and 9.3): <c>GetMyStorage</c>, <c>GetUserStorage</c>, <c>SetUserQuota</c> and
/// <c>RecomputeUsage</c>. The user operations are global (they do not depend on a Node) and follow <see cref="StorageAdministrationPolicy"/>,
/// auditing every denial; failures are <see cref="SpaceException"/>, the same type the Space use cases raise, so the adapters map one type.
/// </summary>
public sealed class StorageQuotas(
    IStorageQueries queries,
    IUserQuotaRepository userQuotas,
    IUsageCounterStore usage,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    IAuditLog audit,
    TimeProvider time)
{
    public const string UserNotFound = "user_not_found";

    /// <summary>Any principal sees the data of its own user (the trash counts, storage.md 2.6).</summary>
    public async Task<UserStorageView> GetMyStorageAsync(CurrentPrincipal principal, CancellationToken ct) =>
        UserStorageView.From(await queries.GetUserStorageSummaryAsync(principal.UserId, ct));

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
                var before = (await userQuotas.GetAsync(user, token))?.QuotaBytes;
                await userQuotas.SetAsync(new UserQuota(user, quotaBytes), token);
                return before;
            }, ct);
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.QuotaChanged,
                AuditOutcome.Succeeded, null, userId,
                new Dictionary<string, string>
                {
                    ["scope"] = "user",
                    ["previousQuotaBytes"] = previous?.ToString() ?? "none",
                    ["quotaBytes"] = quotaBytes?.ToString() ?? "none",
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
        foreach (var scope in scopes)
        {
            var drift = await usage.RecomputeAsync(scope, ct);
            if (drift == 0)
                continue;
            corrected++;
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.UsageDriftCorrected, AuditOutcome.Succeeded,
                null, scope.Id,
                new Dictionary<string, string>
                {
                    ["scopeType"] = scope.Type.ToString().ToLowerInvariant(),
                    ["driftBytes"] = drift.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }, null), ct);
        }
        return new RecomputeUsageResult(scopes.Count, corrected);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    /// <summary>Role and session first (a caller that may not manage users learns nothing about the target), then the target must exist, then the policy over it.</summary>
    private async Task RequireManageableAsync(CurrentPrincipal principal, Guid userId, string operation, string? sourceAddress, CancellationToken ct)
    {
        await EvaluateAsync(principal, principal.UserId, IdentityRole.User, userId, operation, sourceAddress, ct);
        var target = await identity.GetUserSummaryAsync(userId, ct) ?? throw new StorageDomainException(UserNotFound, "The user does not exist.");
        await EvaluateAsync(principal, target.Id, target.Role, userId, operation, sourceAddress, ct);
    }

    private async Task EvaluateAsync(CurrentPrincipal principal, Guid ownerId, IdentityRole ownerRole, Guid targetId, string operation, string? sourceAddress, CancellationToken ct)
    {
        var decision = StorageAdministrationPolicy.Evaluate(principal, ownerId, ownerRole);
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
