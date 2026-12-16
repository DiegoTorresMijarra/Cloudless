using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer: structure and key of the path of an entry of the plan (backup.md section 2.4).</summary>
public class RelativePathKeyTests
{
    private static string Normalize(string segment) => segment.ToUpperInvariant();

    [Fact]
    public void A_path_with_an_empty_segment_is_rejected_with_invalid_path() =>
        Invalid(() => RelativePathKey.Create("FOTOS", "2026//a.jpg", Normalize));

    [Theory]
    [InlineData("/a.jpg")]
    [InlineData("a.jpg/")]
    [InlineData("a/./b")]
    [InlineData("a/../b")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("/")]
    public void Empty_dot_and_dot_dot_segments_are_rejected(string path) => Invalid(() => RelativePathKey.Create("FOTOS", path, Normalize));

    [Fact]
    public void A_null_path_is_rejected() => Invalid(() => RelativePathKey.Create("FOTOS", null!, Normalize));

    [Fact]
    public void The_key_is_the_normalized_source_a_slash_and_the_normalized_segments()
    {
        var key = RelativePathKey.Create("FOTOS", "2026/Verano/img.JPG", Normalize);
        Assert.Equal("FOTOS", key.NormalizedSource);
        Assert.Equal(["2026", "Verano", "img.JPG"], key.Segments);
        Assert.Equal("FOTOS/2026/VERANO/IMG.JPG", key.Value);
    }

    [Fact]
    public void Two_paths_that_differ_only_in_case_have_the_same_key() =>
        Assert.Equal(RelativePathKey.Create("S", "Foto.jpg", Normalize).Value, RelativePathKey.Create("S", "foto.jpg", Normalize).Value);

    [Fact]
    public void The_segment_normalizer_is_the_callers()
    {
        var key = RelativePathKey.Create("S", "a/b", s => "<" + s + ">");
        Assert.Equal("S/<a>/<b>", key.Value);
    }

    [Fact]
    public void The_path_limits_are_inclusive()
    {
        var limits = new PathLimits(PathMaxChars: 10, PathMaxSegments: 3);
        Assert.Equal(3, RelativePathKey.Split("a/b/ccccc", limits).Count);          // 9 chars, 3 segments
        Assert.Equal(10, "aaaaaaaaaa".Length);
        Assert.Single(RelativePathKey.Split("aaaaaaaaaa", limits));                   // 10 chars
        Invalid(() => RelativePathKey.Split("aaaaaaaaaaa", limits));                  // 11 chars
        Invalid(() => RelativePathKey.Split("a/b/c/d", limits));                      // 4 segments
    }

    [Fact]
    public void The_default_limits_are_1024_characters_and_64_segments()
    {
        Assert.Equal(64, RelativePathKey.Split(string.Join('/', Enumerable.Repeat("a", 64))).Count);
        Invalid(() => RelativePathKey.Split(string.Join('/', Enumerable.Repeat("a", 65))));
        Assert.Single(RelativePathKey.Split(new string('a', 1024)));
        Invalid(() => RelativePathKey.Split(new string('a', 1025)));
    }

    private static void Invalid(Action act) => Assert.Equal(BackupErrorCodes.InvalidPath, Assert.Throws<BackupDomainException>(act).Code);
}
