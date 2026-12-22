using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class NodeNameTests
{
    // Escenario: normalización de nombres
    [Theory]
    [InlineData("Foto.JPG", "foto.jpg")]
    [InlineData("Café", "Café")]
    [InlineData("ÁRBOL", "árbol")]
    public void Names_that_differ_only_in_case_or_normalization_form_have_the_same_NormalizedName(string a, string b)
    {
        var x = NodeName.Create(a);
        var y = NodeName.Create(b);

        Assert.Equal(x.NormalizedName, y.NormalizedName);
        Assert.Equal(a, x.Value);
        Assert.Equal(b, y.Value);
    }

    [Fact]
    public void Sharp_s_and_SS_are_different_names_because_only_simple_upper_casing_is_used()
    {
        Assert.NotEqual(NodeName.Create("straße").NormalizedName, NodeName.Create("STRASSE").NormalizedName);
    }

    [Fact]
    public void The_name_is_kept_as_typed_without_trimming()
    {
        Assert.Equal("  a b  ", NodeName.Create("  a b  ").Value);
    }

    // Escenario: nombre inválido
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\u0007b")]
    [InlineData("a\0b")]
    [InlineData("a\u007Fb")]
    [InlineData("a\nb")]
    public void Invalid_names_fail_with_invalid_name(string value)
    {
        var error = Assert.Throws<StorageDomainException>(() => NodeName.Create(value));
        Assert.Equal("invalid_name", error.Code);
    }

    [Fact]
    public void A_lone_surrogate_fails_with_invalid_name()
    {
        Assert.Equal("invalid_name", Assert.Throws<StorageDomainException>(() => NodeName.Create(new string('\uD800', 1))).Code);
    }

    [Fact]
    public void A_null_name_and_a_256_character_name_fail_with_invalid_name()
    {
        Assert.Equal("invalid_name", Assert.Throws<StorageDomainException>(() => NodeName.Create(null)).Code);
        Assert.Equal("invalid_name", Assert.Throws<StorageDomainException>(() => NodeName.Create(new string('a', 256))).Code);
    }

    [Fact]
    public void The_length_limit_is_checked_after_NFC()
    {
        // 255 x "e" + U+0301 composes to 255 characters (NFC), so it is valid even though it has 256 UTF-16 units.
        var composed = new string('a', 254) + "é";
        Assert.Equal(256, composed.Length);
        Assert.NotNull(NodeName.Create(composed).Value);
        Assert.NotNull(NodeName.Create(new string('a', 255)).Value);
    }

    [Theory]
    [InlineData("<>:\"|?*\\")]
    [InlineData("...")]
    [InlineData(".hidden")]
    [InlineData("a b")]
    [InlineData("日本語.txt")]
    public void NTFS_forbidden_characters_and_odd_names_are_accepted(string value)
    {
        Assert.Equal(value, NodeName.Create(value).Value);
    }

    private static readonly Gen<string> ValidText =
        Gen.String[Gen.Char["abcXYZ0123éÉßñÑ\u0301日 ."], 1, 40];

    [Fact]
    public void Normalizing_is_idempotent()
    {
        ValidText.Sample(text =>
        {
            var once = NodeName.Normalize(text);
            return NodeName.Normalize(once) == once;
        });
    }

    // Escenario: nombre con sufijo (0145, storage.md 12.6)
    public static TheoryData<string, int, string> Suffixes => new()
    {
        { "informe.pdf", 1, "informe (1).pdf" },
        { ".bashrc", 1, ".bashrc (1)" },
        { "archivo.tar.gz", 1, "archivo.tar (1).gz" },
        { "nota.", 1, "nota. (1)" },
        { "sin", 2, "sin (2)" },
        { "informe (1).pdf", 1, "informe (1) (1).pdf" },
        { new string('a', 251) + ".pdf", 1, new string('a', 247) + " (1).pdf" },
        { new string('a', 255), 1, new string('a', 251) + " (1)" },
        { new string('a', 246) + "\U0001F600bbb.pdf", 1, new string('a', 246) + " (1).pdf" },
        { "a." + new string('x', 253), 1, "a." + new string('x', 249) + " (1)" },
    };

    [Theory]
    [MemberData(nameof(Suffixes))]
    public void The_suffix_goes_before_the_extension_and_the_name_stays_within_the_limit(string name, int number, string expected)
    {
        var suffixed = NodeName.Create(name).WithSuffix(number);

        Assert.Equal(expected, suffixed.Value);
        Assert.True(NodeName.TryCreate(suffixed.Value, out var valid));
        Assert.Equal(valid.NormalizedName, suffixed.NormalizedName);
    }
}
