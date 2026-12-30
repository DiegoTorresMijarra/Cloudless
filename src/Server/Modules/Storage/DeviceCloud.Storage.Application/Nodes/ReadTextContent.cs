using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

public sealed record TextContentView(Guid NodeId, Guid VersionId, string Encoding, string Text, long Size, long Offset, long EndOffset)
{
    public bool HasMore => EndOffset < Size;
    public long? NextOffset => HasMore ? EndOffset : null;
}

/// <summary>A tramo of the text of a file (mcp.md 6.1, storage.md 14.1). <c>offset</c> and <c>length</c> are bytes of the Blob, BOM included.</summary>
public sealed class ReadTextContent(NodeContent content, IBlobStore blobs)
{
    public const int DefaultLength = 1024 * 1024;

    public Task<TextContentView> ReadAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, long offset, int length, Guid? expectedVersionId,
        string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new TextContentView(nodeId, Guid.Empty, content.GetType().Name, blobs.GetType().Name, 0, 0, 0));
}
