namespace DeviceCloud.Ingest.Domain;

/// <summary>What to do when a file with the same name exists (ingest.md 12.3). Storage applies it.</summary>
public enum InteractiveNamePolicy { AddVersion, FailIfExists, CreateWithSuffix }

/// <summary>One element of <c>POST /api/uploads/interactive</c> as received, before validation.</summary>
public sealed record InteractiveItemRequest(
    string? ClientKey, string? RelativePath, long? Size, string? MTime, string? NamePolicy, string? Sha256);

/// <summary>A valid element. <c>RelativePath</c> is made of normalized names; <c>Sha256</c> is lowercase hex without prefix.</summary>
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

    /// <summary>The shape rules that reject the whole request: a non empty list and a distinct <c>clientKey</c> per element.</summary>
    public static bool IsWellFormed(IReadOnlyList<InteractiveItemRequest?>? items) => false;

    /// <param name="normalizeName">The name rule of Storage: the normalized name, or null when invalid.</param>
    public static IReadOnlyList<InteractiveItemOutcome> Validate(
        IReadOnlyList<InteractiveItemRequest?> items, long maxFileBytes, int maxSegments, Func<string, string?> normalizeName) => [];
}
