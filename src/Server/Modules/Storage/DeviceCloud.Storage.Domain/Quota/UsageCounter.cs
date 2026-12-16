namespace DeviceCloud.Storage.Domain;

public enum QuotaScope
{
    Space,
    User,
}

/// <summary>Raised when a change does not fit; carries the scope that rejected it (<c>space</c> or <c>user</c>).</summary>
public sealed class QuotaExceededException(QuotaScope scope)
    : StorageDomainException(StorageErrorCodes.QuotaExceeded, $"The {scope.ToString().ToLowerInvariant()} quota would be exceeded.")
{
    public QuotaScope Scope { get; } = scope;
}

/// <summary>
/// Result of evaluating a change on a <see cref="UsageCounter"/>. <see cref="ThresholdReached"/> is the warning to publish
/// (80 or 100) or null; <see cref="NewWarnedThreshold"/> is the value to store. A rejected change keeps <see cref="NewUsedBytes"/>
/// as it was; its 100 % warning is stored in a separate transaction (section 2.6).
/// </summary>
public sealed record UsageEvaluation(bool Fits, long NewUsedBytes, int? NewWarnedThreshold, int? ThresholdReached)
{
    public void EnsureFits(QuotaScope scope)
    {
        if (!Fits) throw new QuotaExceededException(scope);
    }
}

/// <summary>A usage counter of a Space or a user with its quota and the last threshold warned (storage.md section 2.6).</summary>
public sealed record UsageCounter(long UsedBytes, long? QuotaBytes, int? WarnedThreshold, long ReservedBytes = 0)
{
    public const int WarningPercent = 80;
    public const int FullPercent = 100;

    /// <summary>Evaluates adding <paramref name="deltaBytes"/> (negative to release). Growth must fit beside <see cref="ReservedBytes"/>; the thresholds count only <see cref="UsedBytes"/>. Pure: the caller persists the result.</summary>
    public UsageEvaluation Evaluate(long deltaBytes)
    {
        if (QuotaBytes is not { } quota)
            return new UsageEvaluation(true, Math.Max(0, UsedBytes + deltaBytes), WarnedThreshold, null);

        // Only growth can be rejected: a release or an equal-size replacement never fails, even above a lowered quota.
        if (deltaBytes > 0 && UsedBytes + ReservedBytes + deltaBytes > quota)
        {
            var warn = WarnedThreshold != FullPercent;
            return new UsageEvaluation(false, UsedBytes, FullPercent, warn ? FullPercent : null);
        }

        var used = Math.Max(0, UsedBytes + deltaBytes);
        var level = LevelOf(used, quota);
        // A stored threshold above the level the usage had before the change is stale (a rejection stored 100 % at half usage, or the quota was
        // raised): it must not hide the next warning, so it is lowered to that level first.
        var warned = Math.Min(Rank(WarnedThreshold), LevelOf(UsedBytes, quota));
        var effective = warned == 0 ? null : (int?)warned;
        if (deltaBytes > 0 && level > warned)
            return new UsageEvaluation(true, used, level == 0 ? null : level, level);
        if (level < warned)
            return new UsageEvaluation(true, used, level == 0 ? null : level, null);
        return new UsageEvaluation(true, used, effective, null);
    }

    /// <summary>The threshold this usage is at (80, 100 or null), whatever was warned before; null without a quota.</summary>
    public int? Level
    {
        get
        {
            if (QuotaBytes is not { } quota)
                return null;
            var level = LevelOf(UsedBytes, quota);
            return level == 0 ? null : level;
        }
    }

    private static int Rank(int? threshold) => threshold ?? 0;

    private static int LevelOf(long used, long quota) =>
        used >= quota ? FullPercent
        : used * 100 >= quota * WarningPercent ? WarningPercent
        : 0;
}

public readonly record struct UserUsageDelta(UserId UserId, long DeltaBytes);

/// <summary>Net usage changes of admitting a Version: one for the Space and one or two for users.</summary>
public sealed record UsagePlan(long SpaceDeltaBytes, IReadOnlyList<UserUsageDelta> UserDeltas)
{
    /// <summary>
    /// Section 2.6. Without a replaced Version the new size is added everywhere. With one (versioning off) the Space gets the net delta;
    /// users get the net delta if the same user authored both, otherwise the replaced author is released and the uploader is charged in full.
    /// </summary>
    public static UsagePlan ForAdmission(FileVersion stored, FileVersion? replaced)
    {
        if (replaced is null)
            return new UsagePlan(stored.Size, [new UserUsageDelta(stored.UploadedByUserId, stored.Size)]);

        var space = stored.Size - replaced.Size;
        return replaced.UploadedByUserId == stored.UploadedByUserId
            ? new UsagePlan(space, [new UserUsageDelta(stored.UploadedByUserId, space)])
            : new UsagePlan(space,
            [
                new UserUsageDelta(replaced.UploadedByUserId, -replaced.Size),
                new UserUsageDelta(stored.UploadedByUserId, stored.Size),
            ]);
    }

    /// <summary>Deleting a Version by hand (0058): its size is released from the Space and from the user who uploaded it (not from who deletes).</summary>
    public static UsagePlan ForRemoval(FileVersion removed) =>
        new(-removed.Size, [new UserUsageDelta(removed.UploadedByUserId, -removed.Size)]);
}
