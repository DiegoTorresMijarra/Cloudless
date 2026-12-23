using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>A ZIP ticket just issued. <see cref="Ticket"/> is a secret: it travels only in the answer and in the URL.</summary>
public sealed record IssuedZipTicket(string Ticket, long FileCount, long TotalBytes, DateTimeOffset ExpiresAt);

/// <summary>
/// Prepares the download of a folder as a ZIP (issue 0142, storage.md 12.5): the list of what the caller may read is fixed here, within the
/// limits, and served later through a content ticket.
/// </summary>
public sealed class ZipDownloads(
    INodeRepository nodes,
    IFileVersionRepository versions,
    NodeAccessGuard guard,
    IAuthorizationQueries authorizationQueries,
    IStorageReadSnapshot snapshot,
    IContentTicketStore tickets,
    ZipDownloadLimiter limiter,
    IStorageSettings settings,
    IAuditLog audit,
    TimeProvider time)
{
    private const int BlockSize = 500;

    public async Task<IssuedZipTicket> IssueAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(nodeId), ct);
        if (node is null || node.IsTrashed)
            throw new NodeException(NodeErrorCodes.NodeNotFound);
        var access = await guard.RequireAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        if (node.Kind == NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFolder, "Only a folder can be downloaded as a ZIP.");

        var current = settings.Current;
        var zip = current.Zip;
        if (!limiter.CanStart(principal.UserId, zip.MaxConcurrentPerUser, zip.MaxConcurrentGlobal))
            throw new NodeException(NodeErrorCodes.TooManyZipDownloads, "Hay demasiadas descargas en ZIP en curso.");

        // These decisions cover the whole Space: nothing below can be unreadable.
        var wholeSpace = access.Basis is DecisionBasis.Owner or DecisionBasis.Superadmin or DecisionBasis.AdminAssignment;
        var listing = await snapshot.ReadAsync(token => ScanAsync(principal, node.Id, wholeSpace, zip, token), ct);

        var fileName = ZipEntryNames.Sanitize(node.Name.Value) + ".zip";
        var ticket = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var expiresAt = tickets.Add(ContentTickets.Hash(ticket), new ZipContentTicket(
            principal, principal.SessionId ?? throw new InvalidOperationException("A content ticket needs a Session."), nodeId, fileName, listing.Entries));
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.ZipPrepared,
            AuditOutcome.Succeeded, nodeId, null, new Dictionary<string, string>
            {
                ["fileCount"] = listing.FileCount.ToString(CultureInfo.InvariantCulture),
                ["totalBytes"] = listing.TotalBytes.ToString(CultureInfo.InvariantCulture),
            }, sourceAddress), ct);
        return new IssuedZipTicket(ticket, listing.FileCount, listing.TotalBytes, expiresAt!.Value);
    }

    private sealed record Listing(IReadOnlyList<ZipEntryPlan> Entries, long FileCount, long TotalBytes);

    /// <summary>Level by level, in blocks, so that a huge folder is cut at the limit instead of being loaded whole.</summary>
    private async Task<Listing> ScanAsync(CurrentPrincipal principal, NodeId root, bool wholeSpace, ZipSettings zip, CancellationToken ct)
    {
        var entries = new List<ZipEntryPlan>();
        long scanned = 0, fileCount = 0, totalBytes = 0;
        var folders = new Queue<(NodeId Id, string Path, DateTimeOffset UpdatedAt)>();
        folders.Enqueue((root, "", default));
        while (folders.TryDequeue(out var folder))
        {
            var names = new ZipEntryNames();
            var included = 0;
            string? cursor = null;
            do
            {
                var take = (int)Math.Min(BlockSize, zip.MaxScan - scanned + 1);
                var page = await nodes.ListChildrenAsync(folder.Id, new ChildrenQuery(take, cursor), ct);
                cursor = page.NextCursor;
                scanned += page.Items.Count;
                if (scanned > zip.MaxScan)
                    throw new NodeException(NodeErrorCodes.ZipScanLimitExceeded,
                        "La carpeta tiene demasiados elementos para prepararla en ZIP. Descarga una subcarpeta o usa el export a disco externo.")
                    {
                        Extensions = new Dictionary<string, object?> { ["scanned"] = scanned, ["maxScan"] = zip.MaxScan },
                    };

                var items = wholeSpace ? page.Items : await ReadableAsync(principal, page.Items, ct);
                var current = await versions.GetCurrentManyAsync([.. items.Where(i => i.Kind == NodeKind.File).Select(i => i.Id)], ct);
                foreach (var item in items)
                {
                    if (item.Kind != NodeKind.File)
                    {
                        folders.Enqueue((item.Id, folder.Path + names.Reserve(item.Name.Value, isDirectory: true) + "/", item.UpdatedAt));
                        included++;
                    }
                    else if (current.TryGetValue(item.Id, out var version))
                    {
                        fileCount++;
                        totalBytes += version.Size;
                        entries.Add(new ZipEntryPlan(folder.Path + names.Reserve(item.Name.Value, isDirectory: false), version.BlobHash,
                            item.Id.Value, version.Id.Value, version.Size, version.SourceMTime));
                        included++;
                    }
                }

                if (fileCount > zip.MaxFiles || totalBytes > zip.MaxBytes)
                    throw new NodeException(NodeErrorCodes.ZipTooLarge,
                        "La carpeta supera los límites de la descarga en ZIP. Descarga una subcarpeta o usa el export a disco externo.")
                    {
                        Extensions = new Dictionary<string, object?>
                        {
                            ["fileCount"] = fileCount,
                            ["totalBytes"] = totalBytes,
                            ["maxFiles"] = zip.MaxFiles,
                            ["maxBytes"] = zip.MaxBytes,
                        },
                    };
            }
            while (cursor is not null);

            if (included == 0 && folder.Path.Length > 0)
                entries.Add(new ZipEntryPlan(folder.Path, null, folder.Id.Value, null, 0, folder.UpdatedAt));
        }
        return new Listing(entries, fileCount, totalBytes);
    }

    private async Task<IReadOnlyList<NodeListItem>> ReadableAsync(CurrentPrincipal principal, IReadOnlyList<NodeListItem> items, CancellationToken ct)
    {
        if (items.Count == 0)
            return items;
        var decisions = await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, [.. items.Select(i => i.Id.Value)], ct);
        return [.. items.Where(i => decisions.GetValueOrDefault(i.Id.Value) is AuthorizationDecision.Allowed)];
    }
}
