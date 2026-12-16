using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer: the mass-deletion threshold (backup.md section 2.6, Q75). The percentage base is the active Files per source before the links.</summary>
public class MassDeletionPolicyTests
{
    private static readonly MassDeletionPolicy Default = new();

    private static bool Massive(MassDeletionPolicy policy, IEnumerable<(string Source, long Active, int Deleted)> sources) =>
        policy.IsMassive(sources.ToDictionary(s => s.Source, s => s.Active), sources.ToDictionary(s => s.Source, s => s.Deleted));

    [Fact]
    public void The_defaults_are_100_files_20_percent_and_50_files_per_source() =>
        Assert.Equal(new MassDeletionPolicy(100, 20, 50), Default);

    [Fact]
    public void A_source_of_200_files_with_60_deleted_is_massive() => Assert.True(Massive(Default, [("A", 200, 60)]));

    [Fact]
    public void A_source_of_10_files_with_5_deleted_is_not_massive() => Assert.False(Massive(Default, [("A", 10, 5)]));

    [Fact]
    public void Three_sources_of_40_files_with_101_deleted_in_total_are_massive() =>
        Assert.True(Massive(Default, [("A", 40, 34), ("B", 40, 34), ("C", 40, 33)]));

    [Fact]
    public void Nothing_deleted_is_not_massive() => Assert.False(Massive(Default, []));

    [Theory]
    [InlineData(100, false)] // MassDeletionMaxFiles: more than 100
    [InlineData(101, true)]
    public void The_absolute_count_is_more_than_100_in_the_whole_run(int deleted, bool expected) =>
        Assert.Equal(expected, Massive(Default, [("A", 100_000, deleted)]));

    [Theory]
    [InlineData(100, 101)]
    [InlineData(1, 100)]
    public void The_absolute_count_adds_up_the_sources(int first, int second) =>
        Assert.Equal(first + second > 100, Massive(Default, [("A", 10_000, first), ("B", 10_000, second)]));

    [Theory]
    [InlineData(50, 10, false)] // exactly 20 %
    [InlineData(50, 11, true)]  // 22 %
    [InlineData(50, 50, true)]
    [InlineData(49, 49, false)] // below MassDeletionMinSourceFiles: the percentage does not apply
    [InlineData(49, 40, false)]
    [InlineData(60, 12, false)] // exactly 20 %
    [InlineData(60, 13, true)]
    public void The_percentage_applies_from_50_active_files_in_the_source_and_is_strictly_more_than_20(long active, int deleted, bool expected) =>
        Assert.Equal(expected, Massive(Default, [("A", active, deleted)]));

    [Theory]
    [InlineData(1000, 200, false)] // 20.0 %
    [InlineData(1000, 201, true)]  // 20.1 %
    [InlineData(1000, 199, false)]
    public void The_percentage_edge_is_20_against_20_point_1(long active, int deleted, bool expected) =>
        Assert.Equal(expected, Massive(new MassDeletionPolicy(MaxFiles: 100_000), [("A", active, deleted)]));

    [Fact]
    public void The_percentage_is_per_source_not_over_the_sum()
    {
        // 15 % of 200 and 15 % of 200: no source passes 20 %, 60 in total do not pass 100.
        Assert.False(Massive(Default, [("A", 200, 30), ("B", 200, 30)]));
        // A source under 50 files never triggers the percentage even next to a big one.
        Assert.False(Massive(Default, [("A", 1000, 10), ("B", 49, 49)]));
        // One source over 20 % is enough.
        Assert.True(Massive(Default, [("A", 1000, 10), ("B", 50, 11)]));
    }

    [Fact]
    public void A_source_with_deletions_but_without_a_known_base_never_triggers_the_percentage() =>
        Assert.False(Default.IsMassive(new Dictionary<string, long>(), new Dictionary<string, int> { ["A"] = 30 }));

    [Fact]
    public void The_three_figures_are_configurable()
    {
        var policy = new MassDeletionPolicy(MaxFiles: 5, MaxPercent: 50, MinSourceFiles: 10);
        Assert.False(Massive(policy, [("A", 10, 5)]));   // 50 % exactly, 5 files
        Assert.True(Massive(policy, [("A", 10, 6)]));    // 6 > 5
        Assert.True(Massive(policy, [("A", 100, 6)]));   // absolute
        Assert.False(Massive(policy, [("A", 9, 4)]));    // below the minimum
        Assert.True(Massive(new MassDeletionPolicy(MaxFiles: 100, MaxPercent: 50, MinSourceFiles: 10), [("A", 10, 6)]));
    }
}
