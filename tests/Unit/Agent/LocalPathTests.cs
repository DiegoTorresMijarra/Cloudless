using Xunit;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Unit.Tests.Agent;

public class LocalPathTests
{
    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("C:relative")]
    public void Only_absolute_paths_are_accepted(string value) => Assert.Throws<ArgumentException>(() => new LocalPath(value));

    [Theory]
    [InlineData("/home/ana", "Docs", "/home/ana/Docs")]
    [InlineData("/", "home", "/home")]
    [InlineData(@"C:\Users\ana", "Docs", @"C:\Users\ana\Docs")]
    [InlineData(@"C:\", "Users", @"C:\Users")]
    public void A_child_is_appended_with_the_separator_of_the_path(string parent, string name, string child)
    {
        var path = new LocalPath(parent).Append(name);

        Assert.Equal((child, name), (path.Value, path.Name));
        Assert.Equal(new LocalPath(parent), path.Parent);
    }

    [Theory]
    [InlineData("/")]
    [InlineData(@"C:\")]
    public void A_root_has_no_parent(string root) => Assert.Null(new LocalPath(root).Parent);

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    public void Append_takes_a_single_segment(string name) =>
        Assert.Throws<ArgumentException>(() => new LocalPath("/home").Append(name));

    [Theory]
    [InlineData("a.txt", true, true)]
    [InlineData(".hidden", true, true)]
    [InlineData("..", false, false)]
    [InlineData("a/b", false, false)]
    [InlineData("a\\b", true, false)]
    [InlineData("a:b", true, false)]
    [InlineData("a*?", true, false)]
    [InlineData("trailing.", true, false)]
    [InlineData("trailing ", true, false)]
    [InlineData("con", true, false)]
    [InlineData("LPT1.txt", true, false)]
    [InlineData("console", true, true)]
    [InlineData("a\u0001", true, false)]
    public void Names_are_validated_per_system(string name, bool linux, bool windows)
    {
        Assert.Equal((linux, windows), (PathRules.Linux.IsValidName(name), PathRules.Windows.IsValidName(name)));
    }

    [Fact]
    public void Names_longer_than_255_are_invalid()
    {
        Assert.False(PathRules.Linux.IsValidName(new string('a', 256)));
        Assert.False(PathRules.Linux.IsValidName(new string('ñ', 128)));
        Assert.True(PathRules.Windows.IsValidName(new string('ñ', 255)));
        Assert.False(PathRules.Windows.IsValidName(new string('a', 256)));
    }

    [Fact]
    public void A_stored_credential_does_not_print_its_refresh_token()
    {
        var credential = new StoredCredential("top-secret", Guid.Empty, [], null, "m", DateTimeOffset.UnixEpoch);

        Assert.DoesNotContain("top-secret", credential.ToString());
    }
}
