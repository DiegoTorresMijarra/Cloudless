using System.Globalization;
using System.Text.RegularExpressions;

namespace DeviceCloud.Ingest.Domain;

/// <summary>What to do when a file with the same name exists (ingest.md 12.3). Storage applies it.</summary>
public enum InteractiveNamePolicy { AddVersion, FailIfExists, CreateWithSuffix }

/// <summary>One element of <c>POST /api/uploads/interactive</c> as received, before validation.</summary>
public sealed record InteractiveItemRequest(
    string? ClientKey, string? RelativePath, long? Size, string? MTime, string? NamePolicy, string? Sha256);

/// <summary>A valid element. <c>RelativePath</c> keeps the names as sent; <c>Sha256</c> is lowercase hex without prefix.</summary>
public sealed record InteractiveItem(
    string ClientKey, string RelativeDirectory, string FileName, string RelativePath, long Size, DateTimeOffset MTime,
    InteractiveNamePolicy NamePolicy, string? Sha256);

/// <summary>Exactly one of <see cref="Item"/> and <see cref="ErrorCode"/> is set.</summary>
public sealed record InteractiveItemOutcome(string ClientKey, InteractiveItem? Item, string? ErrorCode);

public static class InteractiveElementCodes
{
    public const string InvalidPath = "invalid_path";
    public const string DuplicateEntry = "duplicate_entry";
    public const string FileTooLarge = "file_too_large";
    public const string InvalidSize = "invalid_size";
    public const string InvalidMTime = "invalid_mtime";
    public const string InvalidHash = "invalid_hash";
    public const string InvalidBatch = "invalid_batch";
}

/// <summary>Validation of an interactive batch (ingest.md 12.3): an invalid element does not reject the others.</summary>
public static class InteractiveBatch
{
    public const int MaxClientKeyLength = 200;
    private const int MaxPathLength = 4096;

    /// <summary>The shape rules that reject the whole request: a non empty list and a distinct <c>clientKey</c> per element.</summary>
    public static bool IsWellFormed(IReadOnlyList<InteractiveItemRequest?>? items)
    {
        if (items is null || items.Count == 0) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        return items.All(i => i?.ClientKey is { Length: > 0 and <= MaxClientKeyLength } key && keys.Add(key));
    }

    /// <param name="normalizeName">The name rule of Storage: the normalized name, or null when invalid.</param>
    public static IReadOnlyList<InteractiveItemOutcome> Validate(
        IReadOnlyList<InteractiveItemRequest?> items, long maxFileBytes, int maxSegments, Func<string, string?> normalizeName)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var outcomes = new List<InteractiveItemOutcome>(items.Count);
        foreach (var request in items.OfType<InteractiveItemRequest>())
        {
            var key = request.ClientKey ?? "";
            var (item, code) = Parse(key, request, maxFileBytes, maxSegments, normalizeName, paths);
            outcomes.Add(new InteractiveItemOutcome(key, item, code));
        }
        return outcomes;
    }

    private static (InteractiveItem?, string?) Parse(
        string key, InteractiveItemRequest request, long maxFileBytes, int maxSegments, Func<string, string?> normalizeName, HashSet<string> paths)
    {
        if (request.RelativePath is not { Length: > 0 and <= MaxPathLength } path) return (null, InteractiveElementCodes.InvalidPath);
        var segments = path.Split('/');
        if (segments.Length > maxSegments) return (null, InteractiveElementCodes.InvalidPath);
        // Storage's normalized names (case-folded) only decide what is a duplicate; the names are kept as the client sent them.
        var keys = new string[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i].Length == 0 || normalizeName(segments[i]) is not { } name) return (null, InteractiveElementCodes.InvalidPath);
            keys[i] = name;
        }
        var normalized = string.Join('/', segments);
        var duplicateKey = string.Join('/', keys);
        if (normalized.Length > MaxPathLength) return (null, InteractiveElementCodes.InvalidPath);

        if (request.Size is not { } size || size < 0) return (null, InteractiveElementCodes.InvalidSize);
        if (size > maxFileBytes) return (null, InteractiveElementCodes.FileTooLarge);
        if (!TryParseMTime(request.MTime, out var mtime)) return (null, InteractiveElementCodes.InvalidMTime);
        // Exact names only: Enum.TryParse would also accept numbers and any casing.
        var policyIndex = Array.IndexOf(PolicyNames, request.NamePolicy);
        if (policyIndex < 0) return (null, InteractiveElementCodes.InvalidBatch);
        string? hex = null;
        if (request.Sha256 is { } sha256 && (hex = ParseSha256(sha256)) is null) return (null, InteractiveElementCodes.InvalidHash);

        // Only valid elements take a path: the first one wins.
        if (!paths.Add(duplicateKey)) return (null, InteractiveElementCodes.DuplicateEntry);
        var directory = string.Join('/', segments[..^1]);
        return (new InteractiveItem(key, directory, segments[^1], normalized, size, mtime,
            Enum.Parse<InteractiveNamePolicy>(PolicyNames[policyIndex]), hex), null);
    }

    private static readonly string[] PolicyNames = Enum.GetNames<InteractiveNamePolicy>();

    /// <summary>RFC 3339: date, time and an explicit offset. The result is in UTC.</summary>
    private static bool TryParseMTime(string? value, out DateTimeOffset mtime)
    {
        mtime = default;
        return value is not null && Rfc3339.IsMatch(value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out mtime);
    }

    private static readonly Regex Rfc3339 = new(
        @"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d+)?([Zz]|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant);

    /// <summary><c>sha256:</c> followed by 64 lowercase hex digits, as in the backup protocol.</summary>
    private static string? ParseSha256(string value)
    {
        const string prefix = "sha256:";
        if (value.Length != prefix.Length + 64 || !value.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var hex = value[prefix.Length..];
        return hex.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')) ? hex : null;
    }
}
