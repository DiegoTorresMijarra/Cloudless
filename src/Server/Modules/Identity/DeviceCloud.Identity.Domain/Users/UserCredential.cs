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

    private UserCredential() { }

    public static UserCredential CreatePassword(UserCredentialId id, UserId userId, string phcHash, DateTimeOffset now) =>
        new() { Id = id, UserId = userId, Kind = CredentialKind.Password, Secret = ValidatePhc(phcHash), CreatedAt = now };

    public void ReplacePassword(string phcHash) => Secret = ValidatePhc(phcHash);

    public void MarkUsed(DateTimeOffset now) => LastUsedAt = now;

    private static string ValidatePhc(string? phc) =>
        phc is not null && phc.StartsWith(Argon2idPrefix, StringComparison.Ordinal)
            ? phc
            : throw new ArgumentException("A password credential must be an Argon2id PHC string.", nameof(phc));
}
