namespace DeviceCloud.Storage.Domain;

/// <summary>
/// One Version of a <c>File</c> (storage.md section 2.1). Immutable: changes (becoming non-current) produce a copy with <c>with</c>.
/// <see cref="Size"/> is the logical size in bytes.
/// </summary>
public sealed record FileVersion(
    FileVersionId Id,
    NodeId NodeId,
    BlobHash BlobHash,
    long Size,
    DateTimeOffset SourceMTime,
    DateTimeOffset UploadedAt,
    PrincipalRef UploadedBy,
    DeviceId? DeviceId,
    bool IsCurrent = false,
    DateTimeOffset? SupersededAt = null,
    FileVersionId? RestoredFromVersionId = null, string? IdempotencyKey = null)
{
    /// <summary>Order key of section 2.4: (SourceMTime, UploadedAt, Id). The current Version is the one with the greatest key.</summary>
    public static int CompareByKey(FileVersion a, FileVersion b)
    {
        var c = a.SourceMTime.CompareTo(b.SourceMTime);
        if (c != 0) return c;
        c = a.UploadedAt.CompareTo(b.UploadedAt);
        return c != 0 ? c : a.Id.Value.CompareTo(b.Id.Value);
    }

    /// <summary>The user the quota of this Version is charged to.</summary>
    public UserId UploadedByUserId => UploadedBy.OwnerUserId;
}
