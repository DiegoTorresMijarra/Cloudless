using DeviceCloud.Agent.Pc.Core.Platform;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class WindowsPathsTests
{
    [Theory]
    [InlineData(@"c:\Users\ana", @"C:\Users\ana")]
    [InlineData(@"C:\Users\ana\", @"C:\Users\ana")]
    [InlineData(@"c:/Users/ana/", @"C:\Users\ana")]
    [InlineData(@"d:\", @"D:\")]
    [InlineData(@"\\?\c:\Users", @"C:\Users")]
    [InlineData(@"\\?\UNC\server\share\docs\", @"\\server\share\docs")]
    [InlineData(@"\\server\share\docs", @"\\server\share\docs")]
    public void A_root_is_normalized(string input, string expected) => Assert.Equal(expected, WindowsPaths.Normalize(input));

    [Theory]
    [InlineData(@"C:\Users", @"\\?\C:\Users", false)]
    [InlineData(@"\\server\share\docs", @"\\?\UNC\server\share\docs", true)]
    public void The_extended_form_keeps_unc_apart(string path, string extended, bool unc)
    {
        Assert.Equal(extended, WindowsPaths.Extended(path));
        Assert.Equal(unc, WindowsPaths.IsUnc(path));
    }

    [Theory]
    [InlineData(@"C:\data", @"C:\data\a\b.txt", "a/b.txt")]
    [InlineData(@"C:\", @"C:\a.txt", "a.txt")]
    [InlineData(@"C:\Data", @"c:\data\a.txt", "a.txt")]
    [InlineData(@"C:\data", @"C:\data", "")]
    public void A_relative_path_uses_slashes(string root, string path, string expected) =>
        Assert.Equal(expected, WindowsPaths.Relative(new LocalPath(root), new LocalPath(path)));

    [Fact]
    public void A_path_outside_the_root_has_no_relative_path() =>
        Assert.Throws<ArgumentException>(() => WindowsPaths.Relative(new LocalPath(@"C:\data"), new LocalPath(@"C:\database\a")));

    [Theory]
    [InlineData(0x80u, 0u, FsEntryType.File)]
    [InlineData(0x10u, 0u, FsEntryType.Directory)]
    [InlineData(0x410u, 0xA0000003u, FsEntryType.Link)] // junction or mount point
    [InlineData(0x400u, 0xA000000Cu, FsEntryType.Link)] // symbolic link
    [InlineData(0x420u, 0x80000013u, FsEntryType.File)] // deduplicated file: not a name surrogate
    [InlineData(0x410u, 0x9000001Au, FsEntryType.Directory)] // cloud folder
    [InlineData(0x40u, 0u, FsEntryType.Other)]
    public void The_type_of_an_entry(uint attributes, uint tag, FsEntryType expected) =>
        Assert.Equal(expected, WindowsAttributes.Type(attributes, tag));

    [Theory]
    [InlineData(0x2u, "a", FsEntryAttributes.Hidden)]
    [InlineData(0x4u, "a", FsEntryAttributes.System)]
    [InlineData(0x400000u, "a", FsEntryAttributes.CloudPlaceholder)]
    [InlineData(0x40000u, "a", FsEntryAttributes.CloudPlaceholder)]
    [InlineData(0x1000u, "a", FsEntryAttributes.CloudPlaceholder)]
    [InlineData(0x80u, "ok\U0001F600", FsEntryAttributes.None)]
    public void The_flags_of_an_entry(uint attributes, string name, FsEntryAttributes expected) =>
        Assert.Equal(expected, WindowsAttributes.Flags(attributes, name));

    // Not inline data: the metadata of an attribute cannot hold an unpaired surrogate.
    [Fact]
    public void A_name_with_an_unpaired_surrogate_is_undecodable()
    {
        foreach (var name in new[] { "bad\uD800.txt", "bad\uDC00" })
            Assert.Equal(FsEntryAttributes.UndecodableName, WindowsAttributes.Flags(0x80, name));
    }
}
