using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0185: the content of a Version of a File that hangs from a DeviceRoot of the Device.</summary>
public sealed class OpenRestoreContent(RestoreAccess access, JobSupport support, IStorageRestoreReads reads, IStorageQueries storage,
    RestoreDownloadGate gate, IAuditLog audit)
{
    private const string Operation = "backup.restore.content";

    /// <summary>
    /// The DeviceRoot is checked before Storage opens anything (backup.md 15.4). The slot is taken only when there is something to send and
    /// is held by the returned content; each served request is audited, aggregated by Device, DeviceRoot and window.
    /// </summary>
    public async Task<RestoreContentOutcome> ExecuteAsync(CurrentPrincipal principal, Guid versionId, RestoreByteRange? range, string? sourceAddress,
        CancellationToken ct)
    {
        var (roots, code) = await access.RootsAsync(principal, Operation, sourceAddress, ct);
        if (code is not null) return Failed(code);

        var nodeId = await storage.GetVersionNodeIdAsync(versionId, ct);
        var root = nodeId is { } known ? await RootOfAsync(known, roots!, ct) : null;
        if (nodeId is not { } node || root is not { } deviceRoot)
        {
            await support.DeniedAsync(principal, Operation, RestoreErrorCodes.VersionNotFound, nodeId, principal.PrincipalId, sourceAddress, ct);
            return Failed(RestoreErrorCodes.VersionNotFound);
        }

        // A File in the trash is served too: it is still under the DeviceRoot and reading does not take it out (backup.md 15.4).
        var opened = await reads.OpenVersionAsync(principal, versionId, ct);
        if (opened is VersionReadResult.BlobMissing) return Failed(RestoreErrorCodes.BlobMissing);
        if (opened is not VersionReadResult.Found version)
        {
            // Storage refused it (no read, or an older Version without history): it is a denial of the restore as well.
            await support.DeniedAsync(principal, Operation, RestoreErrorCodes.VersionNotFound, node, principal.PrincipalId, sourceAddress, ct);
            return Failed(RestoreErrorCodes.VersionNotFound);
        }

        var (offset, length) = (0L, version.Size);
        if (range is { } asked)
        {
            if (Resolve(asked, version.Size) is not { } resolved)
                return new RestoreContentOutcome(null, RestoreErrorCodes.RangeNotSatisfiable, version.Size);
            (offset, length) = resolved;
        }

        var slot = gate.TryEnter(principal.PrincipalId, support.Settings.MaxConcurrentRestoreDownloadsPerDevice);
        if (slot is null) return Failed(RestoreErrorCodes.TooManyDownloads);

        RestoreContent? content = null;
        try
        {
            var names = await storage.GetNodeNamesAsync([node], ct);
            var stream = await version.OpenRead(range is null ? null : new VersionRange(offset, length), ct);
            content = new RestoreContent(stream, offset, length, version.Size, range is not null, version.ContentHash,
                names.GetValueOrDefault(node, "file"), slot);
            await audit.RecordAsync(new AuditRecord(support.Now, JobSupport.ActorOf(principal), BackupAuditActions.RestoreContentRead,
                AuditOutcome.Succeeded, deviceRoot, null, new Dictionary<string, string>
                {
                    ["count"] = "1",
                    ["bytes"] = length.ToString(CultureInfo.InvariantCulture),
                }, sourceAddress), ct);
            return new RestoreContentOutcome(content, null);
        }
        catch
        {
            if (content is not null) await content.DisposeAsync();
            else slot.Dispose();
            throw;
        }
    }

    private static RestoreContentOutcome Failed(string code) => new(null, code);

    /// <summary>The nearest active DeviceRoot of the Device above the Node, or <c>null</c>.</summary>
    private async Task<Guid?> RootOfAsync(Guid nodeId, IReadOnlyList<Guid> roots, CancellationToken ct)
    {
        foreach (var id in await storage.GetAncestorIdsAsync(nodeId, ct))
        {
            if (roots.Contains(id)) return id;
        }
        return null;
    }

    /// <summary>The bytes a range asks for, cut to the content; <c>null</c> when none of them exists (RFC 9110 14.1).</summary>
    private static (long Offset, long Length)? Resolve(RestoreByteRange range, long size)
    {
        if (range.First is not { } first)
        {
            var suffix = Math.Min(range.Suffix ?? 0, size);
            return suffix > 0 ? (size - suffix, suffix) : null;
        }
        var last = Math.Min(range.Last ?? size - 1, size - 1);
        return first < size && last >= first ? (first, last - first + 1) : null;
    }
}
