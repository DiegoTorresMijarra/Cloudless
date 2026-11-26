using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Identity.Application.Ports;
using Konscious.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Identity.Infrastructure.Passwords;

/// <summary>Argon2id parameters; the defaults are the user's decision (Q21): m = 64 MiB, t = 3, p = 1.</summary>
public sealed class Argon2Options
{
    public int MemoryKiB { get; set; } = 65536;
    public int Iterations { get; set; } = 3;
    public int Parallelism { get; set; } = 1;
}

/// <summary>
/// Argon2id adapter of <see cref="IPasswordHasher"/> (issue 0018). The password is normalized to NFKC and encoded in UTF-8;
/// the result is a PHC string <c>$argon2id$v=19$m=..,t=..,p=..$salt$hash</c> (unpadded base64, 16-byte salt, 32-byte hash).
/// </summary>
public sealed class Argon2idPasswordHasher : IPasswordHasher
{
    private const int SaltLength = 16;
    private const int HashLength = 32;
    private const int Version = 19;

    // Sanity limits for parameters read from a stored string, so a corrupted row cannot make a login allocate gigabytes.
    private const int MaxMemoryKiB = 1024 * 1024;
    private const int MaxIterations = 64;
    private const int MaxParallelism = 64;

    // No password accepted by the policy is longer than this in UTF-16 units (4 * 128), so longer input is rejected
    // before normalizing or hashing it.
    private const int MaxPasswordUnits = 512;

    private readonly int _memoryKiB;
    private readonly int _iterations;
    private readonly int _parallelism;
    private readonly ILogger<Argon2idPasswordHasher> _logger;

    public Argon2idPasswordHasher(Argon2Options options, ILogger<Argon2idPasswordHasher> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Parallelism, 1, nameof(options.Parallelism));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Iterations, 1, nameof(options.Iterations));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MemoryKiB, 8 * options.Parallelism, nameof(options.MemoryKiB));
        _memoryKiB = options.MemoryKiB;
        _iterations = options.Iterations;
        _parallelism = options.Parallelism;
        _logger = logger;
        DummyHash = Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    public string DummyHash { get; }

    public string Hash(string password)
    {
        var bytes = Encode(password) ?? throw new ArgumentException("The password cannot be normalized.", nameof(password));
        try
        {
            var salt = RandomNumberGenerator.GetBytes(SaltLength);
            var hash = Compute(bytes, salt, _memoryKiB, _iterations, _parallelism, HashLength);
            return $"$argon2id$v={Version}$m={_memoryKiB},t={_iterations},p={_parallelism}${B64(salt)}${B64(hash)}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public PasswordVerification Verify(string password, string phc)
    {
        if (!TryParse(phc, out var stored))
        {
            // Never log the string: it is a credential.
            _logger.LogWarning("A stored password hash is not a valid Argon2id PHC string; the verification failed.");
            return PasswordVerification.Failed;
        }

        var bytes = Encode(password);
        if (bytes is null)
            return PasswordVerification.Failed;
        try
        {
            var actual = Compute(bytes, stored.Salt, stored.MemoryKiB, stored.Iterations, stored.Parallelism, stored.Hash.Length);
            if (!CryptographicOperations.FixedTimeEquals(actual, stored.Hash))
                return PasswordVerification.Failed;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        var current = stored.MemoryKiB == _memoryKiB && stored.Iterations == _iterations
                      && stored.Parallelism == _parallelism && stored.Salt.Length == SaltLength
                      && stored.Hash.Length == HashLength;
        return current ? PasswordVerification.Succeeded : PasswordVerification.SucceededRehashNeeded;
    }

    private static byte[]? Encode(string password)
    {
        if (password is null || password.Length > MaxPasswordUnits)
            return null;
        try
        {
            return Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        }
        catch (ArgumentException)
        {
            return null; // ill-formed UTF-16
        }
    }

    private static byte[] Compute(byte[] password, byte[] salt, int memoryKiB, int iterations, int parallelism, int length)
    {
        using var argon2 = new Argon2id(password)
        {
            Salt = salt,
            MemorySize = memoryKiB,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };
        return argon2.GetBytes(length);
    }

    private static string B64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=');

    private static byte[]? FromB64(string s)
    {
        if (s.Length == 0 || s.Contains('='))
            return null;
        try
        {
            return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private readonly record struct StoredHash(int MemoryKiB, int Iterations, int Parallelism, byte[] Salt, byte[] Hash);

    private static bool TryParse(string? phc, out StoredHash stored)
    {
        stored = default;
        var parts = phc?.Split('$');
        if (parts is not { Length: 6 } || parts[0].Length != 0 || parts[1] != "argon2id" || parts[2] != $"v={Version}")
            return false;

        var kv = parts[3].Split(',');
        if (kv.Length != 3 || !TryNumber(kv[0], "m=", out var m) || !TryNumber(kv[1], "t=", out var t)
            || !TryNumber(kv[2], "p=", out var p))
            return false;
        if (m < 8 || m > MaxMemoryKiB || t < 1 || t > MaxIterations || p < 1 || p > MaxParallelism || m < 8 * p)
            return false;

        var salt = FromB64(parts[4]);
        var hash = FromB64(parts[5]);
        if (salt is not { Length: >= 8 and <= 64 } || hash is not { Length: >= 16 and <= 64 })
            return false;

        stored = new StoredHash(m, t, p, salt, hash);
        return true;
    }

    private static bool TryNumber(string text, string prefix, out int value)
    {
        value = 0;
        return text.StartsWith(prefix, StringComparison.Ordinal)
               && int.TryParse(text.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
