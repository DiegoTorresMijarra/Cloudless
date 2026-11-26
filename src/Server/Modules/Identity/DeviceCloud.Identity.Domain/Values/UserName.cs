using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// User name as typed by the user: 3 to 64 ASCII characters from <c>[A-Za-z0-9._-]</c>. Validation runs on the raw
/// characters, before lowercasing, so that look-alikes such as the Kelvin sign never normalize into ASCII.
/// </summary>
public readonly record struct UserName
{
    public const int MinLength = 3;
    public const int MaxLength = 64;

    public string Value { get; }
    public NormalizedUserName Normalized => new(Value.ToLowerInvariant());

    private UserName(string value) => Value = value;

    public static bool TryCreate(string? value, out UserName userName)
    {
        userName = default;
        if (!IsValid(value, allowUpper: true)) return false;
        userName = new UserName(value!);
        return true;
    }

    public static UserName Create(string? value) =>
        TryCreate(value, out var name) ? name : throw new IdentityDomainException(IdentityErrorCodes.InvalidUserName);

    internal static bool IsValid(string? value, bool allowUpper)
    {
        if (value is null || value.Length is < MinLength or > MaxLength) return false;
        foreach (var c in value)
        {
            var ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'
                     || (allowUpper && c is >= 'A' and <= 'Z');
            if (!ok) return false;
        }
        return true;
    }

    public override string ToString() => Value;
}

/// <summary>Canonical (lowercase) user name used for uniqueness and lookups.</summary>
public readonly record struct NormalizedUserName
{
    public string Value { get; }

    internal NormalizedUserName(string value) => Value = value;

    /// <summary>Normalizes user-typed input (any letter case); fails with <c>invalid_username</c> if it is not valid.</summary>
    public static NormalizedUserName From(string? raw) => UserName.Create(raw).Normalized;

    /// <summary>Rebuilds an already normalized value (for example read from storage); it must be lowercase and valid.</summary>
    public static NormalizedUserName FromStored(string value) =>
        UserName.IsValid(value, allowUpper: false)
            ? new NormalizedUserName(value)
            : throw new IdentityDomainException(IdentityErrorCodes.InvalidUserName);

    public override string ToString() => Value;
}
