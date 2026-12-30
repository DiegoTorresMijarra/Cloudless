using System.Text.RegularExpressions;
using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>
/// Rejects <c>Details</c> keys that look like secrets so no use case can leak one by mistake. A key is split into words
/// (on any non-alphanumeric character and on camelCase boundaries) and rejected when a word is on the blacklist:
/// <c>password</c>, <c>token</c>, <c>code</c>, <c>secret</c>, <c>authorization</c> (plus their plural and a few synonyms).
/// </summary>
public static partial class AuditDetailsSanitizer
{
    private static readonly HashSet<string> Blacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwords", "token", "tokens", "code", "codes", "secret", "secrets", "authorization", "passwd", "pwd",
    };

    [GeneratedRegex("[^A-Za-z0-9]+|(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordBoundary();

    public static void EnsureNoSecrets(IReadOnlyDictionary<string, string> details, string? action = null)
    {
        foreach (var key in details.Keys)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidAuditRecordException("Audit Details keys must not be empty.");
            if (WordBoundary().Split(key).Any(Blacklist.Contains))
                throw new InvalidAuditRecordException(
                    $"Audit Details key '{key}' looks like a secret (blacklist: password, token, code, secret, authorization). Never audit secrets.");
        }
    }
}
