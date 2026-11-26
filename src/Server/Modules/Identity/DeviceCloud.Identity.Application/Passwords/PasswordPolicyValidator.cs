using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Passwords;

/// <summary>Stable <c>reasons</c> of <c>password_policy_violation</c> (identity.md section 2.3).</summary>
public static class PasswordPolicyReasons
{
    public const string TooShort = "too_short";
    public const string TooLong = "too_long";
    public const string ContainsControlCharacters = "contains_control_characters";
    public const string CommonPassword = "common_password";
    public const string ContainsUsername = "contains_username";

    public static string Of(PasswordViolation violation) => violation switch
    {
        PasswordViolation.TooShort => TooShort,
        PasswordViolation.TooLong => TooLong,
        PasswordViolation.ContainsControlCharacters => ContainsControlCharacters,
        PasswordViolation.CommonPassword => CommonPassword,
        PasswordViolation.ContainsUsername => ContainsUsername,
        _ => throw new ArgumentOutOfRangeException(nameof(violation), violation, null),
    };
}

/// <summary>Result of validating a password: every violated rule, and the NFKC form to hash when valid.</summary>
public sealed record PasswordPolicyOutcome(string? Normalized, IReadOnlyList<string> Reasons)
{
    public bool IsValid => Reasons.Count == 0;
}

public interface IPasswordPolicyValidator
{
    /// <summary>Applies <see cref="PasswordPolicy"/> and the common-password list; never computes a hash.</summary>
    PasswordPolicyOutcome Validate(string? password, string? userName);
}

public sealed class PasswordPolicyValidator(ICommonPasswordList commonPasswords) : IPasswordPolicyValidator
{
    public PasswordPolicyOutcome Validate(string? password, string? userName)
    {
        var result = PasswordPolicy.Evaluate(password, userName, commonPasswords.Contains);
        return new PasswordPolicyOutcome(result.IsValid ? result.Normalized : null,
            [.. result.Violations.Select(PasswordPolicyReasons.Of)]);
    }
}
