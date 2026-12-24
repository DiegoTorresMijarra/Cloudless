using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>A ticket just issued. <see cref="Ticket"/> is a secret: it travels only in the answer and in the URL.</summary>
public sealed record IssuedContentTicket(string Ticket, DownloadDisposition Disposition, string ContentType, DateTimeOffset ExpiresAt);

/// <summary>The content a ticket opens and how to serve it.</summary>
public sealed record TicketContent(ContentDownload Download, string ContentType, DownloadDisposition Disposition)
{
    /// <summary>Set for a folder ticket: the archive to write instead of <see cref="Download"/>, which only carries its name.</summary>
    public ZipDownload? Zip { get; init; }
}

/// <summary>
/// Issues the content tickets of the PWA and serves them (issue 0141, storage.md 12.4). The ticket is the only credential of the GET, so every use
/// checks again that the Session is active and that the user may still read that Version.
/// </summary>
public sealed class ContentTickets(
    NodeContent content,
    INodeRepository nodes,
    IFileVersionRepository versions,
    IBlobStore blobs,
    NodeAccessGuard guard,
    IContentTicketStore tickets,
    IIdentityQueries identity,
    ZipDownloadLimiter limiter,
    IStorageSettings settings,
    IAuditLog audit,
    TimeProvider time)
{
    private const string OpaqueType = "application/octet-stream";

    /// <summary>
    /// Needs <c>read</c> (<c>history</c> for a previous Version). Only content of the whitelist, detected from its bytes, may be <c>inline</c>:
    /// anything else becomes an <c>attachment</c> of opaque type.
    /// </summary>
    public async Task<IssuedContentTicket> IssueAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, DownloadDisposition disposition, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var version = versionId is { } id ? await versions.GetAsync(new FileVersionId(id), ct) : null;
        var previous = version is { IsCurrent: false } && version.NodeId == node.Id;
        var access = await guard.RequireAsync(principal, previous ? NodeActions.History : NodeActions.Read, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has content.");

        if (versionId is null)
            version = await versions.GetCurrentAsync(node.Id, ct);
        if (version is null || version.NodeId != node.Id)
            throw new NodeException(NodeErrorCodes.VersionNotFound);

        var detected = await DetectAsync(principal, nodeId, version, sourceAddress, ct);
        if (detected is null)
            disposition = DownloadDisposition.Attachment;
        var contentType = detected ?? OpaqueType;

        var ticket = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var expiresAt = tickets.Add(Hash(ticket), new VersionContentTicket(principal, principal.SessionId ?? throw new InvalidOperationException("A content ticket needs a Session."), disposition, nodeId, version.Id.Value, contentType))!.Value;
        return new IssuedContentTicket(ticket, disposition, contentType, expiresAt);
    }

    /// <summary>
    /// The content of a ticket. Every failure of the ticket (unknown, expired, consumed, closed Session, lost permission) is the same
    /// <c>content_ticket_invalid</c>. A GET consumes an <c>attachment</c> ticket whatever its outcome; a HEAD (<paramref name="headersOnly"/>) never
    /// does, ignores the range and does not open the Blob.
    /// </summary>
    public async Task<TicketContent> OpenAsync(string ticket, bool headersOnly, ContentRangeRequest? range, string? sourceAddress, CancellationToken ct)
    {
        var hash = Hash(ticket);
        var opened = tickets.Open(hash, read: !headersOnly);
        if (opened is not (VersionContentTicket or ZipContentTicket))
            throw Invalid();
        var principal = await ActivePrincipalAsync(opened, ct) ?? throw Forget(hash);
        if (opened is ZipContentTicket zip)
            return await OpenZipAsync(zip with { Principal = principal }, hash, headersOnly, sourceAddress, ct);
        var issued = (VersionContentTicket)opened;

        var node = await nodes.GetAsync(new NodeId(issued.NodeId), ct);
        var version = await versions.GetAsync(new FileVersionId(issued.VersionId), ct);
        if (node is null || version is null || version.NodeId != node.Id)
            throw Forget(hash);
        var access = await guard.RequireAsync(principal, version.IsCurrent ? NodeActions.Read : NodeActions.History, issued.NodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw Forget(hash);

        if (headersOnly)
            return new TicketContent(new ContentDownload(Stream.Null, version.Id.Value, version.BlobHash.Value, node.Name.Value, version.Size, 0, version.Size, isPartial: false),
                issued.ContentType, issued.Disposition);
        try
        {
            return new TicketContent(await content.OpenAsync(principal, node, version, range, sourceAddress, ct), issued.ContentType, issued.Disposition);
        }
        catch (RangeNotSatisfiableException e)
        {
            throw new RangeNotSatisfiableException(e.Size, e.FileName) { ContentType = issued.ContentType, Disposition = issued.Disposition };
        }
    }

    /// <summary>
    /// The revalidation in the middle of a ZIP: the same checks as when it was opened. A refusal is audited, because the client only sees the
    /// connection cut.
    /// </summary>
    public async Task<bool> CanContinueZipAsync(ZipContentTicket zip, string? sourceAddress, CancellationToken ct)
    {
        if (await ActivePrincipalAsync(zip, ct) is not { } principal)
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(zip.Principal), StorageAuditActions.AccessDenied,
                AuditOutcome.Denied, zip.RootNodeId, null, new Dictionary<string, string> { ["action"] = NodeActions.Read }, sourceAddress), ct);
            return false;
        }
        return (await guard.RequireAsync(principal, NodeActions.Read, zip.RootNodeId, sourceAddress, ct)).IsAllowed;
    }

    /// <summary>
    /// The principal of a ticket if its Session is still active and its user still <c>Active</c>. The role is read again: the principal of the
    /// ticket is the one of the moment it was issued, and the role may have changed since.
    /// </summary>
    private async Task<CurrentPrincipal?> ActivePrincipalAsync(ContentTicket ticket, CancellationToken ct)
    {
        if (!await identity.IsSessionActiveAsync(ticket.SessionId, ct))
            return null;
        return await identity.GetUserSummaryAsync(ticket.Principal.UserId, ct) is { Status: IdentityUserStatus.Active } user
            ? ticket.Principal with { Role = user.Role }
            : null;
    }

    private async Task<TicketContent> OpenZipAsync(ZipContentTicket zip, string hash, bool headersOnly, string? sourceAddress, CancellationToken ct)
    {
        if (!(await guard.RequireAsync(zip.Principal, NodeActions.Read, zip.RootNodeId, sourceAddress, ct)).IsAllowed)
            throw Forget(hash);

        var limits = settings.Current.Zip;
        IDisposable? lease = null;
        // A GET that finds no free slot has already consumed the ticket: it is not given back.
        if (!headersOnly)
            lease = limiter.TryAcquire(zip.Principal.UserId, limits.MaxConcurrentPerUser, limits.MaxConcurrentGlobal)
                    ?? throw new NodeException(NodeErrorCodes.TooManyZipDownloads, "Hay demasiadas descargas en ZIP en curso.");

        var download = new ZipDownload(zip, (plan, token) => OpenEntryAsync(zip.Principal, plan, sourceAddress, token),
            limits.RecheckEveryFiles, limits.RecheckEveryBytes, lease);
        return new TicketContent(new ContentDownload(Stream.Null, Guid.Empty, "", zip.FileName, 0, 0, 0, isPartial: false), "application/zip", zip.Disposition)
        {
            Zip = download,
        };
    }

    private async Task<Stream> OpenEntryAsync(CurrentPrincipal principal, ZipEntryPlan plan, string? sourceAddress, CancellationToken ct)
    {
        try
        {
            return await blobs.OpenReadAsync(plan.Blob!.Value, null, ct);
        }
        catch (BlobNotFoundException e)
        {
            var version = await versions.GetAsync(new FileVersionId(plan.VersionId!.Value), ct)
                          ?? throw new BlobMissingException(plan.Blob!.Value.Value, plan.VersionId!.Value, e);
            throw await content.BlobMissingAsync(principal, plan.NodeId, version, e, sourceAddress);
        }
    }

    private async Task<string?> DetectAsync(CurrentPrincipal principal, Guid nodeId, FileVersion version, string? sourceAddress, CancellationToken ct)
    {
        if (version.Size == 0)
            return null;
        var header = new byte[(int)Math.Min(version.Size, ContentSniffer.HeaderLength)];
        try
        {
            await using var stream = await blobs.OpenReadAsync(version.BlobHash, new ByteRange(0, header.Length), ct);
            var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            return ContentSniffer.Detect(header.AsSpan(0, read));
        }
        catch (BlobNotFoundException e)
        {
            throw await content.BlobMissingAsync(principal, nodeId, version, e, sourceAddress);
        }
    }

    internal static string Hash(string ticket) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));

    private static NodeException Invalid() => new(NodeErrorCodes.ContentTicketInvalid);

    private NodeException Forget(string hash)
    {
        tickets.Remove(hash);
        return Invalid();
    }
}
