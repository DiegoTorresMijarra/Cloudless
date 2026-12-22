using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>How the content is offered to the browser.</summary>
public enum DownloadDisposition { Inline, Attachment }

/// <summary>
/// What a content ticket grants, to whom and in which Session (storage.md 12.4). Abstract: each kind of download (a Version here) adds what it serves.
/// </summary>
public abstract record ContentTicket(CurrentPrincipal Principal, Guid SessionId, DownloadDisposition Disposition);

/// <summary>A ticket for one Version of a File. The type was detected from the bytes when it was issued: a Version is immutable.</summary>
public sealed record VersionContentTicket(CurrentPrincipal Principal, Guid SessionId, DownloadDisposition Disposition, Guid NodeId, Guid VersionId, string ContentType)
    : ContentTicket(Principal, SessionId, Disposition);

/// <summary>
/// The issued tickets, keyed by the SHA-256 of the ticket (the ticket itself is never kept). Expired entries are not returned and are released
/// without a job. An <c>attachment</c> ticket not used in <c>AttachmentStartTimeout</c> expires; an <c>inline</c> one expires after <c>IdleTimeout</c>
/// without use or <c>InlineMaxLifetime</c> from its creation, whichever comes first.
/// </summary>
public interface IContentTicketStore
{
    /// <summary>Keeps the ticket, discarding the oldest of its Session over <c>MaxPerSession</c>. Returns when it expires at the latest.</summary>
    DateTimeOffset Add(string ticketHash, ContentTicket ticket);

    /// <summary>
    /// The live ticket, counting this as a use of it; null if unknown or expired. With <paramref name="read"/>, an <c>attachment</c> ticket is
    /// consumed: it is removed atomically, so only one of several simultaneous readers gets it.
    /// </summary>
    ContentTicket? Open(string ticketHash, bool read);

    void Remove(string ticketHash);

    /// <summary>Entries held, expired or not.</summary>
    int Count { get; }
}
