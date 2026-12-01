using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>The counter a change is charged to: a Space or a user (<see cref="QuotaScope"/> is the <c>ScopeType</c>).</summary>
public readonly record struct UsageScope(QuotaScope Type, Guid Id)
{
    public static UsageScope ForSpace(SpaceId space) => new(QuotaScope.Space, space.Value);
    public static UsageScope ForUser(UserId user) => new(QuotaScope.User, user.Value);
}

/// <summary>A counter as stored. <see cref="WarnedThreshold"/> is the last warning published (80 or 100) or null.</summary>
public sealed record UsageSnapshot(UsageScope Scope, long UsedBytes, int? WarnedThreshold);

/// <summary>
/// Result of <see cref="IUsageCounterStore.TryAddAsync"/> and <see cref="IUsageCounterStore.SubtractAsync"/>: the value before and after.
/// When the quota rejects the change, <see cref="Exceeded"/> is true and both values are the unchanged usage.
/// </summary>
public sealed record UsageChange(UsageScope Scope, bool Exceeded, long BeforeBytes, long AfterBytes);

/// <summary>Result of <see cref="IUsageCounterStore.RecomputeAsync"/>: the stored value, the real one and their difference.</summary>
public sealed record UsageRecompute(UsageScope Scope, long PreviousBytes, long ActualBytes)
{
    public long Drift => ActualBytes - PreviousBytes;
}

/// <summary>Quota of a user in bytes; null means no limit.</summary>
public sealed record UserQuota(UserId UserId, long? QuotaBytes);
