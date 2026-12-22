using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>A ticket just issued. <see cref="Ticket"/> is a secret: it travels only in the answer and in the URL.</summary>
public sealed record IssuedContentTicket(string Ticket, DownloadDisposition Disposition, string ContentType, DateTimeOffset ExpiresAt);

/// <summary>The content a ticket opens and how to serve it.</summary>
public sealed record TicketContent(ContentDownload Download, string ContentType, DownloadDisposition Disposition);

/// <summary>Issues the content tickets of the PWA and serves them (issue 0141, storage.md 12.4).</summary>
#pragma warning disable CS9113
public sealed class ContentTickets(
    NodeContent content,
    INodeRepository nodes,
    IFileVersionRepository versions,
    IBlobStore blobs,
    NodeAccessGuard guard,
    IContentTicketStore tickets,
    IIdentityQueries identity)
{
    public Task<IssuedContentTicket> IssueAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, DownloadDisposition disposition, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new IssuedContentTicket("", disposition, "", default));

    public Task<TicketContent> OpenAsync(string ticket, bool headersOnly, ContentRangeRequest? range, string? sourceAddress, CancellationToken ct) =>
        throw new NodeException(NodeErrorCodes.ContentTicketInvalid);
}
