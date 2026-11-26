using System.Globalization;
using System.Text;

namespace DeviceCloud.Identity.Domain;

public enum PasswordViolation
{
    TooShort,
    TooLong,
    ContainsControlCharacters,
    ContainsUsername,
}

/// <summary>Outcome of <see cref="PasswordPolicy.Evaluate"/>. <see cref="Normalized"/> is what must be hashed.</summary>
public sealed record PasswordPolicyResult(string? Normalized, IReadOnlyList<PasswordViolation> Violations)
{
    public bool IsValid => Violations.Count == 0;
}

/// <summary>
/// NIST SP 800-63B password rules (Q15): NFKC, 12 to 128 code points, no composition rules, no control characters
/// and not containing the user name. The common-password list is added by the application layer (issue 0018).
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    // NFKC never needs more than 4 input code units to build one output code point, so anything longer than
    // 4 * MaxLength is too long whatever it normalizes to; this avoids normalizing huge inputs.
    private const int NormalizationCeiling = 4 * MaxLength;

    public static PasswordPolicyResult Evaluate(string? password, string? userName)
    {
        var violations = new List<PasswordViolation>();
        if (password is null)
            return new PasswordPolicyResult(null, [PasswordViolation.TooShort]);
        if (password.Length > NormalizationCeiling)
            return new PasswordPolicyResult(null, [PasswordViolation.TooLong]);

        string normalized;
        try
        {
            normalized = password.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // Ill-formed UTF-16 (lone surrogates) cannot be normalized or encoded.
            return new PasswordPolicyResult(null, [PasswordViolation.ContainsControlCharacters]);
        }

        var codePoints = 0;
        var hasControl = false;
        foreach (var rune in normalized.EnumerateRunes())
        {
            codePoints++;
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control) hasControl = true;
        }

        if (codePoints < MinLength) violations.Add(PasswordViolation.TooShort);
        if (codePoints > MaxLength) violations.Add(PasswordViolation.TooLong);
        if (hasControl) violations.Add(PasswordViolation.ContainsControlCharacters);

        if (!string.IsNullOrEmpty(userName)
            && normalized.Contains(userName.Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase))
            violations.Add(PasswordViolation.ContainsUsername);

        return new PasswordPolicyResult(normalized, violations);
    }
}
