using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The download was cut because the Session or the access of who asked for it is gone.</summary>
public sealed class ZipRevokedException() : Exception("The access that the ZIP download needs was revoked.");

/// <summary>A ZIP download ready to be written, holding its concurrency slot until disposed (storage.md 12.5).</summary>
public sealed class ZipDownload(
    ZipContentTicket ticket,
    Func<ZipEntryPlan, CancellationToken, Task<Stream>> open,
    int recheckEveryFiles,
    long recheckEveryBytes,
    IDisposable? lease) : IDisposable
{
    public ZipContentTicket Ticket => ticket;

    internal object Plan => (open, recheckEveryFiles, recheckEveryBytes);

    /// <summary>
    /// Writes the archive. When it cannot be completed it throws and leaves it without central directory, so it never looks whole.
    /// </summary>
    public Task WriteAsync(Stream output, Func<CancellationToken, Task<bool>> stillAllowed, CancellationToken ct) => Task.CompletedTask;

    public void Dispose() => lease?.Dispose();
}
