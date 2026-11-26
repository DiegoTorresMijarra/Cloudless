using DeviceCloud.Identity.Infrastructure.Setup;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0021: the in-memory installation code (Q23).</summary>
public sealed class InstallationCodeStoreTests
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    [Fact]
    public void Without_an_issued_code_nothing_verifies()
    {
        var store = new InstallationCodeStore();

        Assert.False(store.Verify("AAAA-AAAA-AAAA"));
        Assert.False(store.Verify(null));
        Assert.False(store.Verify(""));
    }

    [Fact]
    public void Issues_twelve_Crockford_symbols_formatted_in_groups_of_four()
    {
        var code = new InstallationCodeStore().Issue();

        Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}$", code);
        Assert.All(code.Replace("-", ""), c => Assert.Contains(c, Alphabet));
    }

    [Fact]
    public void Every_issue_replaces_the_previous_code()
    {
        var store = new InstallationCodeStore();
        var first = store.Issue();
        var second = store.Issue();

        Assert.NotEqual(first, second);
        Assert.False(store.Verify(first));
        Assert.True(store.Verify(second));
    }

    [Fact]
    public void Verification_does_not_consume_the_code_and_invalidate_does()
    {
        var store = new InstallationCodeStore();
        var code = store.Issue();

        Assert.False(store.Verify("AAAA-AAAA-AAAA"));
        Assert.True(store.Verify(code));
        Assert.True(store.Verify(code));
        store.Invalidate();
        Assert.False(store.Verify(code));
    }

    [Fact]
    public void Typed_input_is_normalized_for_case_and_separators()
    {
        var store = new InstallationCodeStore();
        var code = store.Issue();
        var plain = code.Replace("-", "");

        Assert.True(store.Verify(plain.ToLowerInvariant()));
        Assert.True(store.Verify($"  {plain[..4]} {plain[4..8]}  {plain[8..]} "));
        Assert.True(store.Verify(plain));
    }

    [Theory]
    [InlineData("O", "0")]
    [InlineData("I", "1")]
    [InlineData("L", "1")]
    [InlineData("o", "0")]
    [InlineData("ab-cd ef", "ABCDEF")]
    public void Look_alike_letters_are_read_as_digits(string typed, string canonical) =>
        Assert.Equal(canonical, InstallationCodeStore.Normalize(typed));

    [Fact]
    public void Wrong_length_or_symbols_do_not_verify()
    {
        var store = new InstallationCodeStore();
        var code = store.Issue();

        Assert.False(store.Verify(code + "A"));
        Assert.False(store.Verify(code[..^1]));
        Assert.False(store.Verify("!!!!-!!!!-!!!!"));
    }
}
