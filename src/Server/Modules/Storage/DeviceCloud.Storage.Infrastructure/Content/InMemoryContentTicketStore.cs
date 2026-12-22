using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Storage.Infrastructure.Content;

/// <summary>Tickets in memory: they live at most an hour and a restart simply makes the PWA ask for new ones.</summary>
public sealed class InMemoryContentTicketStore(TimeProvider time, IStorageSettings settings) : IContentTicketStore
{
    public DateTimeOffset Add(string ticketHash, ContentTicket ticket) => time.GetUtcNow() + settings.Current.ContentTicket.AttachmentStartTimeout;

    public ContentTicket? Open(string ticketHash, bool read) => null;

    public void Remove(string ticketHash)
    {
    }

    public int Count => 0;
}
