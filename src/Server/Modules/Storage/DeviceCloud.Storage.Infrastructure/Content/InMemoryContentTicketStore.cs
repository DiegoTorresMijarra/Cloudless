using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Storage.Infrastructure.Content;

/// <summary>
/// Tickets in memory: they live at most an hour and a restart simply makes the PWA ask for new ones. Every <see cref="Add"/> releases the expired
/// ones, so the entries never exceed those issued in the last hour (and <c>MaxPerSession</c> per Session) without any job.
/// A ZIP ticket carries the list of its entries, so the pending ones are capped apart, per user and in total.
/// </summary>
public sealed class InMemoryContentTicketStore(TimeProvider time, IStorageSettings settings) : IContentTicketStore
{
    private sealed class Entry(ContentTicket ticket, DateTimeOffset created, long order)
    {
        public ContentTicket Ticket { get; } = ticket;
        public DateTimeOffset Created { get; } = created;
        public long Order { get; } = order;
        public DateTimeOffset LastUsed { get; set; } = created;
    }

    private const int MaxPendingZipPerUser = 2;
    private const int MaxPendingZip = 8;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _order;

    public DateTimeOffset? Add(string ticketHash, ContentTicket ticket)
    {
        var limits = settings.Current.ContentTicket;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            foreach (var key in _entries.Where(e => IsExpired(e.Value, now, limits)).Select(e => e.Key).ToList())
                _entries.Remove(key);

            if (ticket is ZipContentTicket)
            {
                if (!MakeRoomForZip(ticket.Principal.UserId))
                    return null;
            }
            else
            {
                var ofSession = _entries.Where(e => e.Value.Ticket is not ZipContentTicket && e.Value.Ticket.SessionId == ticket.SessionId)
                    .OrderBy(e => e.Value.Order).Select(e => e.Key).ToList();
                foreach (var key in ofSession.Take(ofSession.Count - limits.MaxPerSession + 1))
                    _entries.Remove(key);
            }

            _entries[ticketHash] = new Entry(ticket, now, _order++);
            return now + (ticket.Disposition == DownloadDisposition.Attachment ? limits.AttachmentStartTimeout : limits.InlineMaxLifetime);
        }
    }

    // Only the caller's own tickets are ever discarded: at the total, somebody without one is turned away.
    private bool MakeRoomForZip(Guid userId)
    {
        var pending = _entries.Where(e => e.Value.Ticket is ZipContentTicket).OrderBy(e => e.Value.Order).ToList();
        var own = pending.Where(e => e.Value.Ticket.Principal.UserId == userId).Select(e => e.Key).ToList();
        var full = pending.Count >= MaxPendingZip;
        if (own.Count >= MaxPendingZipPerUser || (full && own.Count > 0))
        {
            _entries.Remove(own[0]);
            return true;
        }
        return !full;
    }

    public ContentTicket? Open(string ticketHash, bool read)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(ticketHash, out var entry))
                return null;
            var now = time.GetUtcNow();
            var expired = IsExpired(entry, now, settings.Current.ContentTicket);
            if (expired || (read && entry.Ticket.Disposition == DownloadDisposition.Attachment))
                _entries.Remove(ticketHash);
            if (expired)
                return null;
            entry.LastUsed = now;
            return entry.Ticket;
        }
    }

    public void Remove(string ticketHash)
    {
        lock (_gate)
            _entries.Remove(ticketHash);
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    // A HEAD does not extend an attachment ticket: its limit counts from the creation.
    private static bool IsExpired(Entry entry, DateTimeOffset now, ContentTicketSettings limits) =>
        entry.Ticket.Disposition == DownloadDisposition.Attachment
            ? now >= entry.Created + limits.AttachmentStartTimeout
            : now >= entry.LastUsed + limits.IdleTimeout || now >= entry.Created + limits.InlineMaxLifetime;
}
