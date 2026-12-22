namespace DeviceCloud.Identity.Domain;

/// <summary>A user's credential. Today only a password stored as an Argon2id PHC string (hashing lives in Infrastructure).</summary>
public sealed class UserCredential
{
    private const string Argon2idPrefix = "$argon2id$";

    public UserCredentialId Id { get; private set; }
    public UserId UserId { get; private set; }
    public CredentialKind Kind { get; private set; }
    public string Secret { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }

    /// <summary>Last time the user set a new password (their own change or a reset). A silent rehash does not count.</summary>
    public DateTimeOffset? ChangedAt { get; private set; }

    private UserCredential() { }

    public static UserCredential CreatePassword(UserCredentialId id, UserId userId, string phcHash, DateTimeOffset now) =>
        new() { Id = id, UserId = userId, Kind = CredentialKind.Password, Secret = ValidatePhc(phcHash), CreatedAt = now };

    /// <summary>The user sets a new password: it is what <see cref="ChangedAt"/> records.</summary>
    public void ChangePassword(string phcHash, DateTimeOffset now)
    {
        Secret = ValidatePhc(phcHash);
        ChangedAt = now;
    }

    /// <summary>Rehash of the same password with newer parameters: the password did not change.</summary>
    public void ReplacePassword(string phcHash) => Secret = ValidatePhc(phcHash);

    public void MarkUsed(DateTimeOffset now) => LastUsedAt = now;

    private static string ValidatePhc(string? phc) =>
        phc is not null && phc.StartsWith(Argon2idPrefix, StringComparison.Ordinal)
            ? phc
            : throw new ArgumentException("A password credential must be an Argon2id PHC string.", nameof(phc));
}
