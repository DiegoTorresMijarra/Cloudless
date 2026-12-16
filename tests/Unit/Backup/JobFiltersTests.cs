using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer: the syntax of the filters of a Job (backup.md section 2.2); the server never filters, the agent does.</summary>
public class JobFiltersTests
{
    [Fact]
    public void No_filters_is_valid_and_empty()
    {
        var f = JobFilters.None;
        Assert.Empty(f.Include);
        Assert.Empty(f.Exclude);
        Assert.Null(f.MaxFileSizeBytes);
        Assert.False(f.ExcludeHidden);
    }

    [Fact]
    public void Glob_patterns_with_star_double_star_and_question_mark_are_valid()
    {
        var f = JobFilters.Create(["**/*.jpg", "DCIM/**", "a?c.txt"], ["**/node_modules/**", "*.tmp"], maxFileSizeBytes: 1_000_000, excludeHidden: true);
        Assert.Equal(["**/*.jpg", "DCIM/**", "a?c.txt"], f.Include);
        Assert.Equal(["**/node_modules/**", "*.tmp"], f.Exclude);
        Assert.Equal(1_000_000, f.MaxFileSizeBytes);
        Assert.True(f.ExcludeHidden);
    }

    [Fact]
    public void Fifty_patterns_of_256_characters_are_the_limit()
    {
        var ok = Enumerable.Range(0, 50).Select(i => new string('a', 255) + (i % 10)).ToList();
        Assert.Equal(50, JobFilters.Create(ok, ok).Include.Count);
        Invalid(() => JobFilters.Create(ok.Append("one-more")));
        Invalid(() => JobFilters.Create(exclude: ok.Append("one-more")));
        Invalid(() => JobFilters.Create([new string('a', 257)]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    [InlineData("***")]
    [InlineData("a****b")]
    public void Malformed_patterns_are_rejected(string pattern)
    {
        Invalid(() => JobFilters.Create([pattern]));
        Invalid(() => JobFilters.Create(exclude: [pattern]));
    }

    [Fact]
    public void A_null_pattern_is_rejected() => Invalid(() => JobFilters.Create([null!]));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void The_maximum_file_size_must_be_positive(long size) => Invalid(() => JobFilters.Create(maxFileSizeBytes: size));

    [Fact]
    public void Equal_filters_compare_equal()
    {
        Assert.Equal(JobFilters.Create(["a"], ["b"], 5, true), JobFilters.Create(["a"], ["b"], 5, true));
    }

    private static void Invalid(Action act) => Assert.Equal(BackupErrorCodes.InvalidFilter, Assert.Throws<BackupDomainException>(act).Code);
}
