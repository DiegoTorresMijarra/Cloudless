using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Passwords;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Collects log entries so tests can assert on level and text.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
}

public class Argon2idPasswordHasherTests
{
    private const string Passphrase = "caballo grapa batería";

    private static Argon2idPasswordHasher Hasher(int memoryKiB = 1024, int iterations = 1, int parallelism = 1,
        CapturingLogger<Argon2idPasswordHasher>? logger = null) =>
        new(new Argon2Options { MemoryKiB = memoryKiB, Iterations = iterations, Parallelism = parallelism },
            logger ?? new CapturingLogger<Argon2idPasswordHasher>());

    [Fact]
    public void Defaults_are_the_parameters_decided_by_the_user()
    {
        var o = new Argon2Options();
        Assert.Equal((65536, 3, 1), (o.MemoryKiB, o.Iterations, o.Parallelism));
    }

    [Fact]
    public void Hash_and_verify_round_trip_with_a_phc_string()
    {
        var hasher = Hasher();
        var phc = hasher.Hash(Passphrase);
        Assert.StartsWith("$argon2id$v=19$m=1024,t=1,p=1$", phc);
        Assert.Equal(PasswordVerification.Succeeded, hasher.Verify(Passphrase, phc));
    }

    [Fact]
    public void Default_parameters_produce_the_documented_phc_header_with_16_byte_salt_and_32_byte_hash()
    {
        var phc = Hasher(65536, 3, 1).Hash(Passphrase);
        var parts = phc.Split('$');
        Assert.Equal(["", "argon2id", "v=19", "m=65536,t=3,p=1"], parts[..4]);
        Assert.Equal(16, Convert.FromBase64String(Pad(parts[4])).Length);
        Assert.Equal(32, Convert.FromBase64String(Pad(parts[5])).Length);
        Assert.DoesNotContain('=', parts[4] + parts[5]);
    }

    private static string Pad(string s) => s + new string('=', (4 - s.Length % 4) % 4);

    [Fact]
    public void A_different_password_fails_including_a_different_letter_case()
    {
        var hasher = Hasher();
        var phc = hasher.Hash(Passphrase);
        Assert.Equal(PasswordVerification.Failed, hasher.Verify("Caballo grapa batería", phc));
    }

    [Fact]
    public void Compatibility_equivalent_forms_verify_after_nfkc()
    {
        var hasher = Hasher();
        var composed = "contraseña-ñandú-ü-largo"; // precomposed
        var decomposed = composed.Normalize(System.Text.NormalizationForm.FormD);
        Assert.NotEqual(composed, decomposed);
        Assert.Equal(PasswordVerification.Succeeded, hasher.Verify(decomposed, hasher.Hash(composed)));
    }

    [Fact]
    public void Each_hash_uses_a_different_salt()
    {
        var hasher = Hasher();
        var a = hasher.Hash(Passphrase);
        var b = hasher.Hash(Passphrase);
        Assert.NotEqual(a, b);
        Assert.NotEqual(a.Split('$')[4], b.Split('$')[4]);
    }

    [Fact]
    public void A_hash_made_with_older_parameters_needs_a_rehash()
    {
        var old = Hasher(memoryKiB: 19456, iterations: 2).Hash(Passphrase);
        var current = Hasher(memoryKiB: 65536, iterations: 3);
        Assert.Equal(PasswordVerification.SucceededRehashNeeded, current.Verify(Passphrase, old));
        Assert.Equal(PasswordVerification.Failed, current.Verify("otra contraseña distinta", old));
    }

    [Fact]
    public void Each_changed_parameter_triggers_a_rehash()
    {
        var phc = Hasher(1024, 1, 1).Hash(Passphrase);
        Assert.Equal(PasswordVerification.SucceededRehashNeeded, Hasher(1024, 2, 1).Verify(Passphrase, phc));
        Assert.Equal(PasswordVerification.SucceededRehashNeeded, Hasher(1024, 1, 2).Verify(Passphrase, phc));
        Assert.Equal(PasswordVerification.SucceededRehashNeeded, Hasher(2048, 1, 1).Verify(Passphrase, phc));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a phc string")]
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA")]                   // missing hash
    [InlineData("$argon2i$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")]    // wrong variant
    [InlineData("$argon2id$v=18$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")]   // wrong version
    [InlineData("$argon2id$v=19$m=abc,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")]   // bad number
    [InlineData("$argon2id$v=19$m=0,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")]     // zero memory
    [InlineData("$argon2id$v=19$m=1024,t=0,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")]  // zero iterations
    [InlineData("$argon2id$v=19$m=99999999,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo")] // absurd memory
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$***$***")]                                  // not base64
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0c2FsdA$aGFzaGhhc2hoYXNo$extra")]
    public void A_corrupt_phc_string_fails_and_logs_a_warning_without_the_string(string phc)
    {
        var logger = new CapturingLogger<Argon2idPasswordHasher>();
        var hasher = Hasher(logger: logger);
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Passphrase, phc));
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        if (phc.Length > 0) Assert.DoesNotContain(phc, entry.Message);
    }

    [Fact]
    public void A_tampered_hash_fails()
    {
        var hasher = Hasher();
        var parts = hasher.Hash(Passphrase).Split('$');
        parts[5] = (parts[5][0] == 'A' ? 'B' : 'A') + parts[5][1..];
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Passphrase, string.Join('$', parts)));
    }

    [Fact]
    public void The_dummy_hash_uses_current_parameters_never_matches_and_is_stable()
    {
        var hasher = Hasher(2048, 2, 1);
        Assert.StartsWith("$argon2id$v=19$m=2048,t=2,p=1$", hasher.DummyHash);
        Assert.Equal(hasher.DummyHash, hasher.DummyHash);
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Passphrase, hasher.DummyHash));
    }

    [Fact]
    public void Invalid_options_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Hasher(memoryKiB: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hasher(iterations: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hasher(parallelism: 0));
    }
}

public class CommonPasswordListTests
{
    [Fact]
    public void Lookup_ignores_letter_case()
    {
        var list = new CommonPasswordList(["Q1w2e3r4t5y6", "", "  ", "password1234"]);
        Assert.Equal(2, list.Count);
        Assert.True(list.Contains("q1w2e3r4t5y6"));
        Assert.True(list.Contains("PASSWORD1234"));
        Assert.False(list.Contains("something else"));
    }

    [Fact]
    public void The_embedded_list_has_about_a_hundred_thousand_entries_and_finds_known_ones()
    {
        var list = CommonPasswordList.LoadEmbedded();
        Assert.InRange(list.Count, 90_000, 110_000);
        Assert.True(list.Contains("123456"));
        Assert.True(list.Contains("QWERTY"));
        Assert.True(list.Contains("q1w2e3r4t5y6"));
        Assert.True(list.Contains("Q1W2E3R4T5Y6"));
        Assert.False(list.Contains("caballo grapa batería"));
    }

    [Fact]
    public void The_embedded_list_is_loaded_once()
    {
        Assert.Same(CommonPasswordList.LoadEmbedded(), CommonPasswordList.LoadEmbedded());
    }

    [Fact]
    public void The_licence_notice_travels_with_the_resource()
    {
        var names = typeof(CommonPasswordList).Assembly.GetManifestResourceNames();
        Assert.Contains(names, n => n.EndsWith("SecLists-LICENSE.txt", StringComparison.Ordinal));
    }
}

public class PasswordPolicyValidatorTests
{
    private sealed class FakeList(params string[] entries) : ICommonPasswordList
    {
        public bool Contains(string normalizedPassword) =>
            entries.Contains(normalizedPassword, StringComparer.OrdinalIgnoreCase);
    }

    private static PasswordPolicyOutcome Validate(string? password, string userName, params string[] common) =>
        new PasswordPolicyValidator(new FakeList(common)).Validate(password, userName);

    [Fact]
    public void Too_short()
    {
        var outcome = Validate("abcdefghijk", "diego");
        Assert.Equal(["too_short"], outcome.Reasons);
        Assert.False(outcome.IsValid);
        Assert.Null(outcome.Normalized);
    }

    [Fact]
    public void No_composition_rules_are_applied()
    {
        var outcome = Validate("solo minusculas y espacios", "diego");
        Assert.True(outcome.IsValid);
        Assert.Equal("solo minusculas y espacios", outcome.Normalized);
    }

    [Fact]
    public void A_common_password_is_rejected_also_when_the_case_changes()
    {
        Assert.Equal(["common_password"], Validate("q1w2e3r4t5y6", "diego", "Q1W2E3R4T5Y6").Reasons);
        Assert.Equal(["common_password"], Validate("Q1w2E3r4T5y6", "diego", "q1w2e3r4t5y6").Reasons);
    }

    [Fact]
    public void The_list_is_compared_on_the_nfkc_form()
    {
        var composed = "contraseña-común";
        Assert.Equal(["common_password"],
            Validate(composed.Normalize(System.Text.NormalizationForm.FormD), "diego", composed).Reasons);
    }

    [Fact]
    public void A_password_containing_the_user_name_is_rejected_ignoring_case()
        => Assert.Equal(["contains_username"], Validate("mi-clave-de-DIEGO-2026", "diego").Reasons);

    [Fact]
    public void Too_long_is_reported_without_hashing_anything()
        => Assert.Equal(["too_long"], Validate(new string('x', 129), "diego").Reasons);

    [Fact]
    public void Control_characters_are_reported()
        => Assert.Equal(["contains_control_characters"], Validate("catorce chars\n", "diego").Reasons);

    [Fact]
    public void Several_reasons_come_together_in_a_stable_order()
        => Assert.Equal(["too_short", "contains_username"], Validate("juan", "juan").Reasons);

    [Fact]
    public void Reasons_cover_every_domain_violation()
    {
        foreach (var v in Enum.GetValues<PasswordViolation>())
            Assert.False(string.IsNullOrEmpty(PasswordPolicyReasons.Of(v)));
    }

    [Fact]
    public void With_the_embedded_list_a_common_twelve_character_password_fails()
    {
        var validator = new PasswordPolicyValidator(CommonPasswordList.LoadEmbedded());
        Assert.Equal(["common_password"], validator.Validate("q1w2e3r4t5y6", "diego").Reasons);
        Assert.Equal(["common_password"], validator.Validate("Q1W2E3R4T5Y6", "diego").Reasons);
        Assert.True(validator.Validate("caballo grapa batería", "diego").IsValid);
    }
}
