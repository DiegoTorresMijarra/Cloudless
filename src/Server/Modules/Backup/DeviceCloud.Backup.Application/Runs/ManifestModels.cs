namespace DeviceCloud.Backup.Application.Runs;

/// <summary>A file of a manifest batch as the adapters hand it over (strings as received: the validation is the use case's).</summary>
public sealed record ManifestFile(string Source, string Path, long Size, string Mtime, string Sha256);

public sealed record ManifestDeletion(string Source, string Path);

public sealed record ManifestCommand(Guid BatchId, IReadOnlyList<ManifestFile> Entries, IReadOnlyList<ManifestDeletion> Deletions);

/// <summary>Result of one file: <c>Result</c> is <c>unchanged</c>, <c>link</c>, <c>upload</c> or <c>error</c> (protocolo-backup.md 4.5).</summary>
public sealed record ManifestFileResult(int Index, Guid? EntryId, string Result, string? UploadId = null, string? Code = null, IReadOnlyList<string>? Warnings = null);

public sealed record ManifestDeletionResult(int Index, Guid? EntryId, string Result, string? Code = null);

/// <summary>The response of a batch; it is stored as received by the first request and returned unchanged on every resend (backup.md 6.4).</summary>
public sealed record ManifestResult(Guid BatchId, IReadOnlyList<ManifestFileResult> Entries, IReadOnlyList<ManifestDeletionResult> Deletions);
