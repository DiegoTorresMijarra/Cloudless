using CsCheck;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0108: strict parsing and formatting of the protocol hash (<c>sha256:</c> plus 64 lowercase hex digits).</summary>
public sealed class ContentHashTests
{
    private const string Valid = "sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    // Escenario: hash del protocolo
    [Theory]
    [InlineData("sha256:9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08")] // uppercase
    [InlineData("md5:9f86d081884c7d659a2feaa0c55ad015")]
    [InlineData("sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0")] // 63 digits
    [InlineData("sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a080")] // 65 digits
    [InlineData("sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0g")] // not hex
    [InlineData("SHA256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")] // prefix case
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")] // no prefix
    [InlineData("sha256:")]
    [InlineData("")]
    [InlineData(null)]
    public void Malformed_hashes_are_rejected(string? text) => Assert.False(ContentHash.TryParse(text, out _));

    [Fact]
    public void A_lowercase_sha256_with_64_digits_is_accepted_and_formats_back_identically()
    {
        Assert.True(ContentHash.TryParse(Valid, out var hash));
        Assert.Equal(Valid, hash.ToString());
        Assert.Equal(32, hash.ToBytes().Length);
    }

    [Fact]
    public void Any_32_bytes_round_trip_through_text_and_back()
    {
        Gen.Byte.Array[32].Sample(bytes =>
        {
            var text = ContentHash.FromBytes(bytes).ToString();
            Assert.Matches("^sha256:[0-9a-f]{64}$", text);
            Assert.True(ContentHash.TryParse(text, out var parsed));
            Assert.Equal(bytes, parsed.ToBytes());
            Assert.Equal(text, parsed.ToString());
        });
    }
}
