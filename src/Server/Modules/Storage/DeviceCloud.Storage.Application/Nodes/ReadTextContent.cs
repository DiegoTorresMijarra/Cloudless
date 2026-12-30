using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Domain;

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
    /// <summary>With less than one whole character the reader could not advance.</summary>
    public const int MinLength = 4;
    public const int MaxLength = 16 * 1024 * 1024;

    public async Task<TextContentView> ReadAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, long offset, int length, Guid? expectedVersionId,
        string? sourceAddress, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, MinLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaxLength);

        var (node, version) = await content.AuthorizeVersionAsync(principal, nodeId, versionId, sourceAddress, ct);
        if (versionId is null && expectedVersionId is { } expected && version.Id.Value != expected)
            throw new NodeException(NodeErrorCodes.VersionChanged, "The current Version is another one.")
            {
                Extensions = new Dictionary<string, object?> { ["versionId"] = version.Id.Value, ["size"] = version.Size },
            };
        if (offset >= version.Size && (version.Size > 0 || offset > 0))
            throw new NodeException(NodeErrorCodes.OffsetOutOfRange, "The offset is past the end of the file.")
            {
                Extensions = new Dictionary<string, object?> { ["size"] = version.Size },
            };
        if (version.Size == 0)
            return new TextContentView(nodeId, version.Id.Value, TextEncodingInfo.Utf8.Name, "", 0, 0, 0);

        try
        {
            var header = await ReadAsync(version, 0, ContentSniffer.HeaderLength, ct);
            var encoding = TextEncodingInfo.Detect(header, version.Size) ?? throw NotText();
            var buffer = await ReadAsync(version, offset, length + TextEncodingInfo.Lookahead, ct);
            var slice = encoding.Slice(buffer, offset, length, version.Size) ?? throw NotText();
            return new TextContentView(nodeId, version.Id.Value, encoding.Name, slice.Text, version.Size, slice.Offset, slice.EndOffset);
        }
        catch (BlobNotFoundException e)
        {
            throw await content.BlobMissingAsync(principal, nodeId, version, e, sourceAddress);
        }
    }

    private static NodeException NotText() => new(NodeErrorCodes.NotText, "The content is not UTF-8 or UTF-16 text.");

    private async Task<byte[]> ReadAsync(FileVersion version, long offset, int length, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(length, version.Size - offset)];
        await using var stream = await blobs.OpenReadAsync(version.BlobHash, new ByteRange(offset, buffer.Length), ct);
        await stream.ReadExactlyAsync(buffer, ct);
        return buffer;
    }
}
