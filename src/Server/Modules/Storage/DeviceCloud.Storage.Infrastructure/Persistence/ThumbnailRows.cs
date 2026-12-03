using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>Row of <c>thumbnail_tasks</c> (storage.md 2.1, 6.14 N7). <see cref="LeasedUntil"/> is the lease of the worker that claimed it.</summary>
internal sealed class ThumbnailTaskRow
{
    public string BlobHash { get; set; } = "";
    public ThumbnailStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Row of <c>thumbnails</c>: the WebP of one size of a Blob, which is a Blob itself.</summary>
internal sealed class ThumbnailRow
{
    public string BlobHash { get; set; } = "";
    public ThumbnailSize Size { get; set; }
    public string ThumbBlobHash { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
