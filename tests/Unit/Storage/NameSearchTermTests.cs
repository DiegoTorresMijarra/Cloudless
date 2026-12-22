using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0140: the term is normalized like <c>NormalizedName</c> and its LIKE wildcards are literal.</summary>
public sealed class NameSearchTermTests
{
    [Theory]
    [InlineData("playa", "PLAYA", "%PLAYA%")]
    [InlineData("Monta\u006E\u0303a", "MONTA\u00D1A", "%MONTA\u00D1A%")] // decomposed input, NFC
    [InlineData("50%_", "50%_", @"%50\%\_%")]
    [InlineData(@"a\b", @"A\B", @"%A\\B%")]
    [InlineData(@"\%", @"\%", @"%\\\%%")]
    public void The_term_is_normalized_and_escaped(string raw, string normalized, string pattern)
    {
        var term = NameSearchTerm.From(raw);

        Assert.Equal(normalized, term.Normalized);
        Assert.Equal(pattern, term.ContainsPattern);
    }
}
