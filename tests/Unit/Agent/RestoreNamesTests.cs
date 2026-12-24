using System.Text;
using CsCheck;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class RestoreNamesTests
{
    private static readonly Gen<string> Hostile = Gen.OneOf(
        Gen.Const("."), Gen.Const(".."), Gen.Const("/"), Gen.Const("\\"), Gen.Const(":"), Gen.Const(" "), Gen.Const("\0"),
        Gen.Const("\u0001"), Gen.Const("CON"), Gen.Const("lpt1"), Gen.Const("C:"), Gen.Const("\ud800"), Gen.Const("\u00e9"),
        Gen.Const("\ud83d\ude00"), Gen.Const("a"), Gen.Const(".txt"), Gen.Const(new string('x', 120)))
        .List[0, 8].Select(parts => string.Concat(parts));

    [Fact]
    public void No_server_name_escapes_its_folder()
    {
        Hostile.Sample(name =>
        {
            foreach (var rules in new[] { PathRules.Linux, PathRules.Windows })
            {
                var safe = RestoreNames.Sanitize(name, rules);

                Assert.True(rules.IsValidName(safe), $"'{name}' became '{safe}'");
                Assert.DoesNotContain('/', safe);
                if (rules == PathRules.Windows)
                    Assert.DoesNotContain('\\', safe);
                Assert.NotEqual(".", safe);
                Assert.NotEqual("..", safe);
                Assert.True(rules.IsValidName(RestoreNames.WithSuffix(safe, 12, rules)));
                var root = new LocalPath("/dest");
                Assert.Equal(root, root.Append(safe).Parent);
                Assert.Equal(safe, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(safe)));
            }
        }, iter: 2000);
    }

    [Theory]
    [InlineData(@"..\..\evil.txt", ".._.._evil.txt")]
    [InlineData("fichero:x", "fichero_x")]
    [InlineData("C:", "C_")]
    [InlineData("a<b>c\"d|e?f*g", "a_b_c_d_e_f_g")]
    [InlineData("tab\there", "tab_here")]
    [InlineData("name. . ", "name")]
    [InlineData("...", "_")]
    [InlineData("..", "__")]
    [InlineData(".", "_")]
    [InlineData("", "_")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("Com7.tar.gz", "_Com7.tar.gz")]
    [InlineData("normal.txt", "normal.txt")]
    public void Windows_names(string name, string expected) =>
        Assert.Equal(expected, RestoreNames.Sanitize(name, PathRules.Windows));

    [Theory]
    [InlineData(@"..\..\evil.txt", @"..\..\evil.txt")]
    [InlineData("a/b", "a_b")]
    [InlineData("a\0b", "a_b")]
    [InlineData("..", "__")]
    [InlineData("CON. ", "CON. ")]
    public void Linux_names(string name, string expected) => Assert.Equal(expected, RestoreNames.Sanitize(name, PathRules.Linux));

    [Theory]
    [InlineData("a.txt", 1, "a (1).txt")]
    [InlineData("archive.tar.gz", 2, "archive.tar (2).gz")]
    [InlineData(".profile", 1, ".profile (1)")]
    [InlineData("dot.", 1, "dot. (1)")]
    public void Suffix_goes_before_the_extension(string name, int number, string expected) =>
        Assert.Equal(expected, RestoreNames.WithSuffix(name, number, PathRules.Linux));

    [Fact]
    public void Long_names_are_shortened_keeping_the_extension()
    {
        var linux = RestoreNames.WithSuffix(new string('\u00e9', 125) + ".txt", 1, PathRules.Linux);
        var windows = RestoreNames.Sanitize(new string('a', 300) + ".txt", PathRules.Windows);

        Assert.EndsWith(" (1).txt", linux);
        Assert.InRange(Encoding.UTF8.GetByteCount(linux), 250, 255);
        Assert.Equal(new string('a', 251) + ".txt", windows);
    }
}
