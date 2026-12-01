namespace DeviceCloud.Identity.Application.Ports;

/// <summary>Outcome of <see cref="IPasswordHasher.Verify"/>.</summary>
public enum PasswordVerification
{
    Failed,
    Succeeded,

    /// <summary>The password is correct but the stored hash uses parameters other than the current ones: rehash it.</summary>
    SucceededRehashNeeded,
}

/// <summary>Password hashing (Argon2id, PHC string). Both operations normalize the password to NFKC first.</summary>
public interface IPasswordHasher
{
    /// <summary>Hashes the password (NFKC, UTF-8) with a fresh random salt and the current parameters.</summary>
    string Hash(string password);

    /// <summary>Constant-time verification. A malformed <paramref name="phc"/> string yields <see cref="PasswordVerification.Failed"/>.</summary>
    PasswordVerification Verify(string password, string phc);

    /// <summary>
    /// Precomputed hash of a random secret nobody knows, created with the current parameters. The login uses
    /// <c>Verify(password, DummyHash)</c> when the user does not exist to equalize timings (identity.md section 9).
    /// </summary>
    string DummyHash { get; }
}

/// <summary>Local list of common passwords (Q15, Q66). No external calls.</summary>
public interface ICommonPasswordList
{
    /// <summary>Whether the NFKC-normalized password is in the list, ignoring letter case.</summary>
    bool Contains(string normalizedPassword);
}
