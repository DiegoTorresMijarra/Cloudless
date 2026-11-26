using System.Security.Cryptography;
using DeviceCloud.Identity.Domain.Errors;

namespace DeviceCloud.Identity.Domain;

/// <summary>Public prefix of a Token (12 alphanumeric characters), used to find it without exposing the secret.</summary>
public readonly record struct TokenPrefix
{
    public const int Length = 12;

    public string Value { get; }

    private TokenPrefix(string value) => Value = value;

    public static TokenPrefix Create(string? value)
    {
        if (value is null || value.Length != Length
            || !value.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
            throw new ArgumentException($"A token prefix has {Length} alphanumeric characters.", nameof(value));
        return new TokenPrefix(value);
    }

    public override string ToString() => Value;
}

/// <summary>SHA-256 digest of a random secret (Invitation, link code or Token). Never the secret itself.</summary>
public readonly struct SecretHash : IEquatable<SecretHash>
{
    public const int ByteLength = 32;

    private readonly byte[]? _bytes;

    private SecretHash(byte[] bytes) => _bytes = bytes;

    public ReadOnlySpan<byte> Bytes => _bytes ?? [];

    public static SecretHash FromBytes(ReadOnlySpan<byte> bytes) =>
        bytes.Length == ByteLength
            ? new SecretHash(bytes.ToArray())
            : throw new ArgumentException($"A SHA-256 digest has {ByteLength} bytes.", nameof(bytes));

    /// <summary>Constant-time comparison.</summary>
    public bool Equals(SecretHash other) => CryptographicOperations.FixedTimeEquals(Bytes, other.Bytes);

    public override bool Equals(object? obj) => obj is SecretHash other && Equals(other);

    public override int GetHashCode() => _bytes is null ? 0 : BitConverter.ToInt32(_bytes, 0);

    public static bool operator ==(SecretHash left, SecretHash right) => left.Equals(right);
    public static bool operator !=(SecretHash left, SecretHash right) => !left.Equals(right);

    public override string ToString() => "[secret-hash]";
}

/// <summary>An action of the ADR-0007 catalog. <c>share</c>, <c>admin</c> and <c>token.issue</c> are sensitive.</summary>
public readonly record struct ScopeAction
{
    public static readonly ScopeAction Read = new("read");
    public static readonly ScopeAction Write = new("write");
    public static readonly ScopeAction Delete = new("delete");
    public static readonly ScopeAction Restore = new("restore");
    public static readonly ScopeAction Move = new("move");
    public static readonly ScopeAction History = new("history");
    public static readonly ScopeAction Share = new("share");
    public static readonly ScopeAction Admin = new("admin");
    public static readonly ScopeAction BackupManage = new("backup.manage");
    public static readonly ScopeAction TokenIssue = new("token.issue");

    public static IReadOnlyList<ScopeAction> Catalog { get; } =
        [Read, Write, Delete, Restore, Move, History, Share, Admin, BackupManage, TokenIssue];

    public string Value { get; }

    private ScopeAction(string value) => Value = value;

    public bool IsSensitive => this == Share || this == Admin || this == TokenIssue;

    /// <summary>Parses a catalog action (case-sensitive); unknown values fail with <c>invalid_scope</c>.</summary>
    public static ScopeAction Parse(string? value)
    {
        foreach (var action in Catalog)
            if (string.Equals(action.Value, value, StringComparison.Ordinal)) return action;
        throw new IdentityDomainException(IdentityErrorCodes.InvalidScope, $"Unknown action '{value}'.");
    }

    public override string ToString() => Value;
}
