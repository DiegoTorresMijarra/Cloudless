using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Storage.Infrastructure.Content;

/// <summary>
/// Tickets in memory: they live at most an hour and a restart simply makes the PWA ask for new ones. Every <see cref="Add"/> releases the expired
/// ones, so the entries never exceed those issued in the last hour (and <c>MaxPerSession</c> per Session) without any job.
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

            var ofSession = _entries.Where(e => e.Value.Ticket.SessionId == ticket.SessionId).OrderBy(e => e.Value.Order).Select(e => e.Key).ToList();
            foreach (var key in ofSession.Take(ofSession.Count - limits.MaxPerSession + 1))
                _entries.Remove(key);

            _entries[ticketHash] = new Entry(ticket, now, _order++);
            return now + (ticket.Disposition == DownloadDisposition.Attachment ? limits.AttachmentStartTimeout : limits.InlineMaxLifetime);
        }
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
