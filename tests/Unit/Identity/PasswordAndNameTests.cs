using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using CsCheck;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class PasswordPolicyTests
{
    [Fact]
    public void A_long_enough_passphrase_without_composition_rules_is_valid()
    {
        var result = PasswordPolicy.Evaluate("correct horse battery", "alice");
        Assert.True(result.IsValid);
        Assert.Equal("correct horse battery", result.Normalized);
    }

    [Theory]
    [InlineData("aaaaaaaaaaaa")]            // 12, no composition rules
    [InlineData("            ")]            // spaces are allowed
    [InlineData("contraseña-ñandú-ü€")]
    public void Boundary_and_unusual_characters_are_accepted(string password) =>
        Assert.True(PasswordPolicy.Evaluate(password, "alice").IsValid);

    [Fact]
    public void Eleven_code_points_are_too_short_and_twelve_are_enough()
    {
        Assert.Equal([PasswordViolation.TooShort], PasswordPolicy.Evaluate(new string('x', 11), "alice").Violations);
        Assert.True(PasswordPolicy.Evaluate(new string('x', 12), "alice").IsValid);
    }

    [Fact]
    public void One_hundred_twenty_eight_code_points_are_accepted_and_one_more_is_too_long()
    {
        Assert.True(PasswordPolicy.Evaluate(new string('x', 128), "alice").IsValid);
        Assert.Equal([PasswordViolation.TooLong], PasswordPolicy.Evaluate(new string('x', 129), "alice").Violations);
    }

    [Fact]
    public void Length_counts_code_points_not_utf16_units()
    {
        // 128 emoji = 128 code points (256 UTF-16 units): valid. 129: too long.
        Assert.True(PasswordPolicy.Evaluate(string.Concat(Enumerable.Repeat("\U0001F600", 128)), "alice").IsValid);
        Assert.Contains(PasswordViolation.TooLong,
            PasswordPolicy.Evaluate(string.Concat(Enumerable.Repeat("\U0001F600", 129)), "alice").Violations);
    }

    [Fact]
    public void Length_is_measured_after_nfkc()
    {
        // Six "fi" ligatures (U+FB01) are 6 code points raw but 12 after NFKC: valid only if measured after.
        var result = PasswordPolicy.Evaluate(string.Concat(Enumerable.Repeat("\uFB01", 6)), "alice");
        Assert.True(result.IsValid);
        Assert.Equal(string.Concat(Enumerable.Repeat("fi", 6)), result.Normalized);
    }

    [Fact]
    public void Password_is_returned_normalized_to_nfkc()
    {
        var decomposed = "éééééééééééé"; // 12 x e + acute
        var result = PasswordPolicy.Evaluate(decomposed, "alice");
        Assert.True(result.IsValid);
        Assert.Equal(string.Concat(Enumerable.Repeat("é", 12)), result.Normalized);
    }

    [Theory]
    [InlineData("alice-is-my-name-1")]
    [InlineData("ALICE-IS-MY-NAME-1")]
    [InlineData("xxxxxxxxxxxxxxxxAlIcE")]
    public void A_password_containing_the_user_name_is_rejected_ignoring_case(string password) =>
        Assert.Equal([PasswordViolation.ContainsUsername], PasswordPolicy.Evaluate(password, "alice").Violations);

    [Fact]
    public void Control_characters_and_ill_formed_text_are_rejected()
    {
        Assert.Contains(PasswordViolation.ContainsControlCharacters,
            PasswordPolicy.Evaluate("long enough\u0007 password", "alice").Violations);
        Assert.Contains(PasswordViolation.ContainsControlCharacters,
            PasswordPolicy.Evaluate("lone surrogate \uD800 here!", "alice").Violations);
    }

    [Fact]
    public void Several_reasons_can_apply_at_once()
    {
        var violations = PasswordPolicy.Evaluate("alice\u0001", "alice").Violations;
        Assert.Equivalent(new[]
        {
            PasswordViolation.TooShort, PasswordViolation.ContainsControlCharacters, PasswordViolation.ContainsUsername,
        }, violations);
    }

    [Fact]
    public void The_common_password_check_receives_the_nfkc_form_and_adds_its_own_violation()
    {
        string? seen = null;
        var result = PasswordPolicy.Evaluate("éééééééééééé", "alice", p => { seen = p; return true; });
        Assert.Equal(string.Concat(Enumerable.Repeat("é", 12)), seen);
        Assert.Equal([PasswordViolation.CommonPassword], result.Violations);
    }

    [Fact]
    public void The_common_password_check_is_not_called_for_too_long_input()
    {
        var called = false;
        var result = PasswordPolicy.Evaluate(new string('x', 129), "alice", _ => called = true);
        Assert.False(called);
        Assert.Equal([PasswordViolation.TooLong], result.Violations);
    }

    [Fact]
    public void Absurdly_long_input_is_rejected_without_normalizing()
    {
        var result = PasswordPolicy.Evaluate(new string('x', 1_000_000), "alice");
        Assert.Equal([PasswordViolation.TooLong], result.Violations);
        Assert.Null(result.Normalized);
    }

    [Fact]
    public void Property_validity_depends_only_on_the_normalized_code_point_count()
    {
        Gen.String["abcdefghij klmnopqrstuvwxyz"].Sample(s =>
        {
            var result = PasswordPolicy.Evaluate(s, userName: "zzzzzzzzzz-not-in-alphabet");
            var count = s.Length;
            return result.IsValid == (count is >= 12 and <= 128);
        });
    }
}

public class UserNameTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("Alice.B-2_x")]
    [InlineData("a1b")]
    public void Valid_names(string raw) => Assert.True(UserName.TryCreate(raw, out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData(" alice")]
    [InlineData("ali ce")]
    [InlineData("alicé")]
    [InlineData("al@ice")]
    [InlineData("Kelvin")]   // Kelvin sign lowercases to ASCII 'k' and must not pass
    [InlineData("İstanbul")] // dotted capital I
    public void Invalid_names_fail_with_invalid_username(string? raw)
    {
        var ex = Assert.Throws<IdentityDomainException>(() => UserName.Create(raw));
        Assert.Equal(IdentityErrorCodes.InvalidUserName, ex.Code);
    }

    [Fact]
    public void Length_limits_are_three_and_sixty_four()
    {
        Assert.True(UserName.TryCreate(new string('a', 64), out _));
        Assert.False(UserName.TryCreate(new string('a', 65), out _));
    }

    [Fact]
    public void Normalization_lowercases_and_stored_values_must_already_be_normalized()
    {
        Assert.Equal("alice.b", NormalizedUserName.From("Alice.B").Value);
        Assert.Throws<IdentityDomainException>(() => NormalizedUserName.FromStored("Alice"));
        Assert.Equal("alice", NormalizedUserName.FromStored("alice").Value);
    }

    private static readonly Gen<string> ValidRaw =
        Gen.Char["abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-"]
            .Array[UserName.MinLength, UserName.MaxLength].Select(c => new string(c));

    [Fact]
    public void Property_normalization_is_idempotent_and_ignores_letter_case()
    {
        ValidRaw.Sample(raw =>
        {
            var normalized = NormalizedUserName.From(raw);
            return NormalizedUserName.From(normalized.Value) == normalized
                   && NormalizedUserName.From(raw.ToUpperInvariant()) == normalized
                   && NormalizedUserName.From(raw.ToLowerInvariant()) == normalized
                   && NormalizedUserName.FromStored(normalized.Value) == normalized;
        });
    }

    [Fact]
    public void Property_a_normalized_name_is_always_lowercase_ascii_of_valid_length()
    {
        ValidRaw.Sample(raw =>
        {
            var value = NormalizedUserName.From(raw).Value;
            return value.Length == raw.Length
                   && value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
        });
    }

    [Fact]
    public void Property_any_string_with_a_character_outside_the_alphabet_is_rejected()
    {
        Gen.String.Where(s => s.Length is >= 3 and <= 64 && s.Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'
                or >= '0' and <= '9' or '.' or '_' or '-')))
            .Sample(s => !UserName.TryCreate(s, out _));
    }
}
