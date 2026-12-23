using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Releases;

/// <summary>Issue 0181: SemVer 2.0 precedence, to tell whether the catalogue has a newer agent.</summary>
public sealed class SemanticVersionTests
{
    [Theory]
    [InlineData("1.5.0", "1.4.2")]
    [InlineData("2.0.0", "1.99.99")]
    [InlineData("1.4.10", "1.4.9")]
    [InlineData("1.5.0", "1.5.0-rc.1")]
    [InlineData("1.5.0-rc.2", "1.5.0-rc.1")]
    [InlineData("1.5.0-rc.11", "1.5.0-rc.2")]
    [InlineData("1.5.0-beta", "1.5.0-alpha.9")]
    [InlineData("1.5.0-alpha.beta", "1.5.0-alpha.1")]
    [InlineData("1.5.0-alpha.1", "1.5.0-alpha")]
    [InlineData("100000000000000000000.0.0", "99999999999999999999.0.0")]
    public void A_higher_precedence_version_is_newer_and_not_the_other_way_round(string higher, string lower)
    {
        Assert.True(SemanticVersion.IsNewer(higher, lower));
        Assert.False(SemanticVersion.IsNewer(lower, higher));
    }

    [Theory]
    [InlineData("1.5.0", "1.5.0")]
    [InlineData("1.5.0+build.2", "1.5.0+build.1")]
    [InlineData("1.5.0-rc.1", "1.5.0-rc.1")]
    public void Equal_precedence_is_not_newer(string a, string b)
    {
        Assert.True(SemanticVersion.TryParse(a, out var left));
        Assert.True(SemanticVersion.TryParse(b, out var right));
        Assert.Equal(0, left!.CompareTo(right));
        Assert.False(SemanticVersion.IsNewer(a, b));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.5")]
    [InlineData("1.5.0.0")]
    [InlineData("v1.5.0")]
    [InlineData("1.5.0-")]
    [InlineData("01.5.0")]
    public void Something_that_is_not_a_version_is_neither_parsed_nor_newer(string? text)
    {
        Assert.False(SemanticVersion.TryParse(text, out _));
        Assert.False(SemanticVersion.IsNewer(text, "1.0.0"));
        Assert.False(SemanticVersion.IsNewer("1.0.0", text));
    }
}
