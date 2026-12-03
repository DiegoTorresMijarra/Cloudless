using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class RetentionAndPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static string Code(Action action) => Assert.Throws<StorageDomainException>(action).Code;

    // Escenario: política inválida
    [Theory]
    [InlineData(0, 90)]
    [InlineData(1001, 90)]
    [InlineData(10, 0)]
    [InlineData(10, 5000)]
    [InlineData(10, 3651)]
    [InlineData(-1, null)]
    public void A_limit_out_of_range_fails_with_invalid_policy(int? maxVersions, int? maxAgeDays)
    {
        Assert.Equal("invalid_policy", Code(() => VersioningPolicy.Create(true, maxVersions, maxAgeDays)));
        Assert.Equal("invalid_policy", Code(() => VersioningPolicy.Create(false, maxVersions, maxAgeDays)));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1000, 3650)]
    [InlineData(null, null)]
    [InlineData(10, null)]
    [InlineData(null, 90)]
    public void Limits_in_range_or_null_are_valid(int? maxVersions, int? maxAgeDays)
    {
        var policy = VersioningPolicy.Create(true, maxVersions, maxAgeDays);

        Assert.Equal(maxVersions, policy.MaxVersions);
        Assert.Equal(maxAgeDays, policy.MaxAgeDays);
    }

    [Fact]
    public void The_default_policy_is_enabled_with_10_versions_and_90_days()
    {
        Assert.True(VersioningPolicy.Default.Enabled);
        Assert.Equal(10, VersioningPolicy.Default.MaxVersions);
        Assert.Equal(90, VersioningPolicy.Default.MaxAgeDays);
    }

    // Escenario: override heredado
    [Fact]
    public void The_nearest_override_wins_over_the_Space_policy_and_replaces_it_entirely()
    {
        var space = VersioningPolicy.Default;
        var fotos = VersioningPolicy.Create(false, null, null);
        var fotosId = NodeId.New();
        var ancestors = new[]
        {
            new AncestorOverride(NodeId.New(), null), // 2026
            new AncestorOverride(fotosId, fotos), // Fotos
            new AncestorOverride(NodeId.New(), null), // root
        };

        var effective = EffectivePolicyResolver.Resolve(space, ancestors);

        Assert.Same(fotos, effective.Policy);
        Assert.Equal(fotosId, effective.InheritedFromNodeId);
    }

    [Fact]
    public void A_closer_override_hides_a_farther_one_and_without_overrides_the_Space_policy_applies()
    {
        var near = VersioningPolicy.Create(true, 3, null);
        var far = VersioningPolicy.Create(false, null, null);
        var nearId = NodeId.New();

        var both = EffectivePolicyResolver.Resolve(VersioningPolicy.Default,
            [new AncestorOverride(nearId, near), new AncestorOverride(NodeId.New(), far)]);
        var none = EffectivePolicyResolver.Resolve(VersioningPolicy.Default, [new AncestorOverride(NodeId.New(), null)]);

        Assert.Same(near, both.Policy);
        Assert.Equal(nearId, both.InheritedFromNodeId);
        Assert.Same(VersioningPolicy.Default, none.Policy);
        Assert.Null(none.InheritedFromNodeId);
    }

    public static TheoryData<bool, int?, int?, bool, int?, int?, bool> Changes => new()
    {
        { true, 10, 90, false, 10, 90, true },     // switched off
        { false, null, null, true, 10, 90, false },  // switched on
        { false, 10, 90, false, 5, 30, false },      // stays off
        { true, 10, 90, true, 10, 90, false },     // same
        { true, 10, 90, true, 5, 90, true },       // fewer versions
        { true, 10, 90, true, 10, 30, true },      // shorter age
        { true, 10, 90, true, 20, 365, false },    // looser
        { true, null, null, true, 10, null, true }, // unlimited to limited
        { true, 10, 90, true, null, null, false },  // limited to unlimited
        { true, 10, 90, true, 20, 30, true },      // one looser, one stricter
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void PolicyChange_tells_when_the_new_policy_is_stricter(bool e1, int? v1, int? a1, bool e2, int? v2, int? a2, bool stricter)
    {
        Assert.Equal(stricter, PolicyChange.IsStricter(VersioningPolicy.Create(e1, v1, a1), VersioningPolicy.Create(e2, v2, a2)));
    }

    // Escenario: retención nunca purga la actual
    [Fact]
    public void Retention_never_purges_the_current_Version_even_if_it_is_old()
    {
        var policy = VersioningPolicy.Create(true, 10, 90);
        // Non-current Versions: position 1 is the newest. Ages (days since SupersededAt): newest are recent, three oldest are > 90 days.
        var nonCurrent = Enumerable.Range(1, 14)
            .Select(i => VersionHistoryTests.Version(i, Now.AddDays(-400 + i), supersededAt: i >= 12 ? Now.AddDays(-5) : Now.AddDays(-5 - i), current: false))
            .ToList();
        // position by key (newest first) is the reverse of i: i = 14 is position 1.
        var current = VersionHistoryTests.Version(99, Now.AddDays(-1), uploadedAt: Now.AddDays(-400), current: true);
        var versions = nonCurrent.Append(current).ToList();

        var purged = RetentionEvaluator.Purgeable(versions, policy, Now);

        Assert.DoesNotContain(purged, v => v.Id == current.Id);
        // Positions 11..14 (i = 4..1) exceed MaxVersions; all others are young enough except none (ages <= 19 days).
        Assert.Equal(nonCurrent.Where(v => v.SourceMTime <= Now.AddDays(-400 + 4)).Select(v => v.Id.Value).Order(), purged.Select(v => v.Id.Value).Order());
    }

    [Fact]
    public void Retention_purges_by_age_counted_from_SupersededAt_inclusive()
    {
        var policy = VersioningPolicy.Create(true, null, 90);
        var current = VersionHistoryTests.Version(1, Now, current: true);
        var exactly = VersionHistoryTests.Version(2, Now.AddDays(-300), supersededAt: Now.AddDays(-90));
        var younger = VersionHistoryTests.Version(3, Now.AddDays(-200), supersededAt: Now.AddDays(-90).AddSeconds(1));
        var olderUpload = VersionHistoryTests.Version(4, Now.AddDays(-500), uploadedAt: Now.AddDays(-500), supersededAt: Now.AddDays(-10));

        var purged = RetentionEvaluator.Purgeable([current, exactly, younger, olderUpload], policy, Now);

        Assert.Equal([exactly.Id], purged.Select(v => v.Id));
    }

    [Fact]
    public void Retention_with_versioning_off_purges_every_non_current_Version()
    {
        var policy = VersioningPolicy.Create(false, 10, 90);
        var current = VersionHistoryTests.Version(1, Now, current: true);
        var others = Enumerable.Range(2, 3).Select(i => VersionHistoryTests.Version(i, Now.AddDays(-i), supersededAt: Now.AddDays(-1))).ToList();

        var purged = RetentionEvaluator.Purgeable([current, .. others], policy, Now);

        Assert.Equal(others.Select(v => v.Id.Value).Order(), purged.Select(v => v.Id.Value).Order());
    }

    [Fact]
    public void Retention_without_limits_purges_nothing()
    {
        var policy = VersioningPolicy.Create(true, null, null);
        var current = VersionHistoryTests.Version(1, Now, current: true);
        var old = VersionHistoryTests.Version(2, Now.AddDays(-9000), supersededAt: Now.AddDays(-8000));

        Assert.Empty(RetentionEvaluator.Purgeable([current, old], policy, Now));
    }

    // Propiedad
    [Fact]
    public void Retention_never_returns_the_current_keeps_at_most_MaxVersions_and_nothing_older_than_MaxAgeDays()
    {
        var count = Gen.Int[0, 25];
        var policyGen = Gen.Select(Gen.Bool, Gen.Int[0, 15].Select(x => x == 0 ? (int?)null : x), Gen.Int[0, 120].Select(x => x == 0 ? (int?)null : x), (e, v, a) => VersioningPolicy.Create(e, v, a));
        Gen.Select(count, Gen.Int[0, int.MaxValue], policyGen).Sample((n, seed, policy) =>
        {
            var random = new Random(seed);
            var versions = Enumerable.Range(1, n)
                .Select(i => VersionHistoryTests.Version(i, Now.AddHours(-random.Next(1, 20000)), supersededAt: Now.AddDays(-random.Next(0, 200))))
                .ToList();
            if (versions.Count > 0)
            {
                var top = versions.OrderBy(v => v, Comparer<FileVersion>.Create(FileVersion.CompareByKey)).Last();
                versions[versions.IndexOf(top)] = top with { IsCurrent = true, SupersededAt = null };
            }

            var purged = RetentionEvaluator.Purgeable(versions, policy, Now);
            var purgedIds = purged.Select(v => v.Id).ToHashSet();
            var remaining = versions.Where(v => !purgedIds.Contains(v.Id)).ToList();
            var remainingNonCurrent = remaining.Where(v => !v.IsCurrent).ToList();

            return purged.All(v => !v.IsCurrent)
                && remaining.Count(v => v.IsCurrent) == versions.Count(v => v.IsCurrent)
                && (!policy.Enabled ? remainingNonCurrent.Count == 0 : true)
                && (policy.MaxVersions is null || remainingNonCurrent.Count <= policy.MaxVersions)
                && (policy.MaxAgeDays is null || remainingNonCurrent.All(v => v.SupersededAt > Now.AddDays(-policy.MaxAgeDays.Value)));
        }, iter: 400);
    }
}
