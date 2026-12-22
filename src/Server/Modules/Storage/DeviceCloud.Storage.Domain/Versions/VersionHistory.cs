namespace DeviceCloud.Storage.Domain;

public enum VersionOutcome
{
    /// <summary>The Version is stored (<see cref="VersionAdmission.Stored"/>).</summary>
    Created,

    /// <summary>Nothing to store: same Blob as the current Version, or a retry of an existing (Blob, SourceMTime).</summary>
    Unchanged,

    /// <summary>Versioning is off and the incoming Version is older than the current one: it is discarded.</summary>
    Superseded,
}

/// <summary>
/// Decision of <see cref="VersionHistory.Admit"/>. <see cref="Demoted"/> are existing Versions that stop being current (already with
/// <c>SupersededAt</c>); <see cref="Replaced"/> is the Version a disabled policy removes, whose size is released from the quotas.
/// </summary>
public sealed record VersionAdmission(
    VersionOutcome Outcome,
    FileVersion? Stored,
    IReadOnlyList<FileVersion> Demoted,
    FileVersion? Replaced);

/// <summary>Decides how a Version enters the history of a File (storage.md sections 2.4 and 2.5). Pure: it persists nothing.</summary>
public static class VersionHistory
{
    /// <param name="existing">All the Versions of the File.</param>
    /// <param name="incoming">The Version that arrives (its <c>IsCurrent</c> and <c>SupersededAt</c> are ignored).</param>
    /// <param name="versioningEnabled">The effective policy's <c>Enabled</c>.</param>
    /// <param name="now">Used as <c>SupersededAt</c> of the Version that stops being current.</param>
    /// <param name="makeCurrent">
    /// The incoming content must end up current (storage.md section 12.6): only the current Blob is idempotent, and a Version whose key is not the
    /// greatest gets <c>SourceMTime = max(now, current + 1 microsecond)</c>.
    /// </param>
    public static VersionAdmission Admit(IReadOnlyCollection<FileVersion> existing, FileVersion incoming, bool versioningEnabled,
        DateTimeOffset now, bool makeCurrent = false)
    {
        var current = existing.FirstOrDefault(v => v.IsCurrent);

        // Idempotence (section 2.4): same Blob as the current Version, or a retry of an existing (BlobHash, SourceMTime).
        if (current is not null && current.BlobHash == incoming.BlobHash
            || !makeCurrent && existing.Any(v => v.BlobHash == incoming.BlobHash && v.SourceMTime == incoming.SourceMTime))
            return new VersionAdmission(VersionOutcome.Unchanged, null, [], null);

        if (makeCurrent && current is not null)
        {
            // timestamptz keeps microseconds: the comparison has to be the one the saved row will give.
            var sourceMTime = Microseconds(incoming.SourceMTime);
            if (FileVersion.CompareByKey(incoming with { SourceMTime = sourceMTime }, current) <= 0)
                sourceMTime = Later(Microseconds(now), current.SourceMTime.AddMicroseconds(1));
            incoming = incoming with { SourceMTime = sourceMTime };
        }

        if (current is null || FileVersion.CompareByKey(incoming, current) > 0)
        {
            var stored = incoming with { IsCurrent = true, SupersededAt = null };
            if (current is null) return new VersionAdmission(VersionOutcome.Created, stored, [], null);
            return versioningEnabled
                ? new VersionAdmission(VersionOutcome.Created, stored, [current with { IsCurrent = false, SupersededAt = now }], null)
                : new VersionAdmission(VersionOutcome.Created, stored, [], current);
        }

        // The incoming Version is older than the current one.
        return versioningEnabled
            ? new VersionAdmission(VersionOutcome.Created, incoming with { IsCurrent = false, SupersededAt = incoming.UploadedAt }, [], null)
            : new VersionAdmission(VersionOutcome.Superseded, null, [], null);
    }

    private static DateTimeOffset Microseconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// Restores a previous Version: a new Version with the same Blob and <c>SourceMTime = now</c> (section 2.4).
    /// Fails with <c>version_already_current</c> when the Blob is the current one and <c>version_not_found</c> when the source is unknown.
    /// </summary>
    public static VersionAdmission Restore(IReadOnlyCollection<FileVersion> existing, FileVersionId sourceVersionId, FileVersionId newVersionId,
        PrincipalRef by, DeviceId? deviceId, bool versioningEnabled, DateTimeOffset now)
    {
        var source = existing.FirstOrDefault(v => v.Id == sourceVersionId)
            ?? throw new StorageDomainException(StorageErrorCodes.VersionNotFound);
        var current = existing.FirstOrDefault(v => v.IsCurrent);
        if (current is not null && current.BlobHash == source.BlobHash)
            throw new StorageDomainException(StorageErrorCodes.VersionAlreadyCurrent);

        // SourceMTime = max(now, current + 1 microsecond) (storage.md 12.6, Q89): timestamptz keeps microseconds, a tick would be lost on save. Never at or before the current Version: with a clock behind the one that wrote it (or a future mtime of the
        // source) the restored Version must still be the greatest by the order key, or "restore" would not make it current.
        var mtime = existing.Where(v => v.IsCurrent).Select(v => v.SourceMTime.AddMicroseconds(1)).Append(now).Max();
        var restored = new FileVersion(newVersionId, source.NodeId, source.BlobHash, source.Size, mtime, now, by, deviceId,
            RestoredFromVersionId: source.Id);
        return Admit(existing, restored, versioningEnabled, now);
    }
}
