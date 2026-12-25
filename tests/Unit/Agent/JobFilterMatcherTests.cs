using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup.Filters;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class JobFilterMatcherTests
{
    private sealed record FilterCase(
        string Name,
        string[] Include,
        string[] Exclude,
        bool ExcludeHidden,
        long? MaxFileSizeBytes,
        string Type,
        string Path,
        long Size,
        string[] Attributes,
        Dictionary<string, bool> Expected);

    private sealed record CaseFile(string Description, FilterCase[] Cases);

    private static readonly FilterCase[] Cases = Load();

    public static TheoryData<string, string> Rows()
    {
        var rows = new TheoryData<string, string>();
        foreach (var @case in Cases)
        {
            foreach (var platform in @case.Expected.Keys)
                rows.Add(@case.Name, platform);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void The_shared_cases_hold(string name, string platform)
    {
        var @case = Cases.Single(c => c.Name == name);
        // Android matches like Windows as far as the agent can tell: without case, and it has no attributes to look at.
        // Except for '\\', which on Android is a character of the name, as on Linux.
        var backslashInName = platform == "android" && @case.Path.Contains('\\');
        var rules = platform == "linux" || backslashInName ? PathRules.Linux : PathRules.Windows;
        var attributes = platform == "android"
            ? FsEntryAttributes.None
            : @case.Attributes.Aggregate(FsEntryAttributes.None, (all, a) => all | Enum.Parse<FsEntryAttributes>(a, ignoreCase: true));
        var matcher = new JobFilterMatcher(
            new AgentFilters(@case.Include, @case.Exclude, @case.MaxFileSizeBytes, @case.ExcludeHidden), rules);

        var takenPart = @case.Type == "directory"
            ? !matcher.IsDirectoryExcluded(@case.Path, attributes)
            : matcher.IsFileIncluded(@case.Path, @case.Size, attributes);

        Assert.Equal(@case.Expected[platform], takenPart);
    }

    [Fact]
    public void Case_names_are_unique() => Assert.Equal(Cases.Length, Cases.Select(c => c.Name).Distinct().Count());

    [Fact]
    public void No_filters_take_everything()
    {
        var matcher = new JobFilterMatcher(null, PathRules.Linux);

        Assert.True(matcher.IsFileIncluded(".git/config", long.MaxValue));
        Assert.False(matcher.IsDirectoryExcluded(".git"));
    }

    [Theory]
    [InlineData(true, "b.md", "a.txt")]
    [InlineData(false, "a.txt", "b.md")]
    public void The_filters_of_a_source_replace_those_of_the_job(bool sourceHasFilters, string included, string left)
    {
        var source = new AgentJobSource("docs", "/home/user/docs", sourceHasFilters ? Include("*.md") : null);
        var job = new AgentJob(Guid.NewGuid(), "job", 1, true, Guid.NewGuid(), default!, default!, [source], Include("*.txt"), default);

        var matcher = JobFilterMatcher.For(job, source, PathRules.Linux);

        Assert.True(matcher.IsFileIncluded(included));
        Assert.False(matcher.IsFileIncluded(left));
    }

    /// <summary>Patterns with '?' are compared by the agent, the rest by the library: both must read '*' and '**' alike.</summary>
    [Fact]
    public void The_own_comparison_reads_stars_like_the_library()
    {
        string[] patterns =
        [
            "a", "*", "*.*", "*.txt", "a*", "a*a", "a**b", "**", "**/a", "**/*.txt", "a/**", "a/**/b", "a/*", "a/", "a/*/",
            "/a/*", "./a/*", "a//b", "**/a/**", "**.txt", "*/b", "a/**/*.txt",
        ];
        string[] paths =
        [
            "a", "b", "aa", "ab", "axxb", "a.txt", ".git", "a/b", "b/a", "a/x/b", "a/x/y/b", "b/a/c", "a/c", "x/a", "x/a.txt",
            "a/b.txt", "a/x/b.txt", "a/x/y/b", "aXb/c",
        ];

        var differences = new List<string>();
        foreach (var pattern in patterns)
        {
            var library = new JobFilterMatcher(Include(pattern), PathRules.Linux);
            var own = SegmentGlob.Parse(pattern, ignoreCase: false);
            differences.AddRange(paths
                .Where(path => library.IsFileIncluded(path) != own.IsMatch(path))
                .Select(path => $"'{pattern}' on '{path}'"));
        }

        Assert.Empty(differences);
    }

    private static AgentFilters Include(params string[] patterns) => new(patterns, [], null, false);

    private static FilterCase[] Load()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent;
        var json = File.ReadAllText(Path.Combine(directory!.FullName, "tests", "Fixtures", "job-filters", "cases.json"));
        return JsonSerializer.Deserialize<CaseFile>(json, JsonSerializerOptions.Web)!.Cases;
    }
}
