using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>
/// A single byte range as the client asked for it (RFC 9110): <c>first-last</c>, <c>first-</c> (<see cref="Last"/> null) or the last
/// <see cref="SuffixLength"/> bytes. The use case resolves it against the size of the Version.
/// <see cref="IfRange"/> is the raw <c>If-Range</c> header: the range applies only if it is exactly the strong ETag of the Version (RFC 9110 13.1.5).
/// </summary>
public sealed record ContentRangeRequest(long? First, long? Last, long? SuffixLength, string? IfRange = null);

/// <summary>An open download. The caller must dispose it: that closes the stream of the Blob store.</summary>
public sealed class ContentDownload(Stream content, Guid versionId, string hash, string fileName, long totalSize, long offset, long length, bool isPartial) : IAsyncDisposable
{
    /// <summary>Streams exactly <see cref="Length"/> bytes, starting at <see cref="Offset"/>; it is never buffered in memory.</summary>
    public Stream Content { get; } = content;

    public Guid VersionId { get; } = versionId;

    /// <summary>SHA-256 of the Blob: the <c>ETag</c>.</summary>
    public string Hash { get; } = hash;

    /// <summary>The name of the Node (the original name of the file).</summary>
    public string FileName { get; } = fileName;

    /// <summary>Size of the whole Version.</summary>
    public long TotalSize { get; } = totalSize;

    public long Offset { get; } = offset;

    public long Length { get; } = length;

    /// <summary>True when a range was requested (the answer is <c>206</c>).</summary>
    public bool IsPartial { get; } = isPartial;

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>Author of a Version: who uploaded it (a user, a Device or a Token) and the user it is charged to.</summary>
public sealed record VersionAuthorView(string Type, Guid Id, Guid UserId);

/// <summary>A Version in the history of a File (storage.md 9.2).</summary>
public sealed record FileVersionView(
    Guid Id, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, VersionAuthorView UploadedBy, Guid? DeviceId, bool IsCurrent, Guid? RestoredFromVersionId);

/// <summary>The Blob of a referenced Version is not in the engine. Adapters answer <c>500 blob_missing</c> and log <see cref="Hash"/>; the client learns nothing else.</summary>
public sealed class BlobMissingException(string hash, Guid versionId, Exception? inner = null) : NodeException(NodeErrorCodes.BlobMissing, "A referenced Blob is missing from the engine.")
{
    public string Hash { get; } = hash;

    public Guid VersionId { get; } = versionId;

    public Exception? EngineError { get; } = inner;
}

/// <summary><c>416</c>. It carries the name of the File so that the answer can have the same headers as the content (storage.md 12.4).</summary>
public sealed class RangeNotSatisfiableException : NodeException
{
    public RangeNotSatisfiableException(long size, string fileName) : base(NodeErrorCodes.RangeNotSatisfiable, "The requested range is outside the content.")
    {
        Size = size;
        FileName = fileName;
        Extensions = new Dictionary<string, object?> { ["size"] = size };
    }

    public long Size { get; }

    public string FileName { get; }

    /// <summary>How the content would have been served: a ticket knows it.</summary>
    public string ContentType { get; init; } = "application/octet-stream";

    public DownloadDisposition Disposition { get; init; } = DownloadDisposition.Attachment;
}

/// <summary>Download the content of a File and read its history of Versions (issue 0057, storage.md 5.2, 9.2).</summary>
public sealed class NodeContent(
    INodeRepository nodes,
    IFileVersionRepository versions,
    IBlobStore blobs,
    NodeAccessGuard guard,
    IAuditLog audit,
    TimeProvider time)
{
    /// <summary>
    /// Opens the content of the current Version (<c>read</c>) or of a previous one (<c>history</c> only: permissions are explicit, with no implications,
    /// authorization.md 2), optionally one range of it. The Blob is read from the engine as a stream: nothing is buffered. A Version of another Node is
    /// <c>version_not_found</c>. A Node in the trash can be downloaded (storage.md 13.2, U2).
    /// </summary>
    public async Task<ContentDownload> DownloadAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, ContentRangeRequest? range, string? sourceAddress, CancellationToken ct)
    {
        var (node, version) = await AuthorizeVersionAsync(principal, nodeId, versionId, sourceAddress, ct);
        return await OpenAsync(principal, node, version, range, sourceAddress, ct);
    }

    /// <summary>The File and the Version (the current one by default) the principal may read: <c>read</c>, or <c>history</c> for a previous one.</summary>
    internal async Task<(Node Node, FileVersion Version)> AuthorizeVersionAsync(CurrentPrincipal principal, Guid nodeId, Guid? versionId, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var version = versionId is { } id ? await versions.GetAsync(new FileVersionId(id), ct) : null;

        // Only a real previous Version of this Node asks for history. The current one, an unknown one or one of another Node ask for read, so who has
        // neither permission gets the same 403 whatever the id, and the existence of Versions is not revealed.
        var previous = version is { IsCurrent: false } && version.NodeId == node.Id;
        await RequireAsync(principal, previous ? NodeActions.History : NodeActions.Read, nodeId, sourceAddress, ct);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has content.");

        if (versionId is null)
            version = await versions.GetCurrentAsync(node.Id, ct);
        if (version is null || version.NodeId != node.Id)
            throw new NodeException(NodeErrorCodes.VersionNotFound);
        return (node, version);
    }

    /// <summary>Opens a Version already authorised: the shared tail of <see cref="DownloadAsync"/> and of the content tickets.</summary>
    internal async Task<ContentDownload> OpenAsync(CurrentPrincipal principal, Node node, FileVersion version, ContentRangeRequest? range, string? sourceAddress, CancellationToken ct)
    {
        var nodeId = node.Id.Value;

        // RFC 9110 13.1.5: If-Range must be exactly the strong ETag; otherwise the Range is ignored and the whole content is served.
        if (range?.IfRange is { } ifRange && ifRange.Trim() != $"\"{version.BlobHash.Value}\"")
            range = null;

        long offset = 0, length = version.Size;
        if (range is not null)
            (offset, length) = Resolve(range, version.Size, node.Name.Value);

        Stream content;
        try
        {
            content = await blobs.OpenReadAsync(version.BlobHash, range is null ? null : new ByteRange(offset, length), ct);
        }
        catch (BlobNotFoundException e)
        {
            throw await BlobMissingAsync(principal, nodeId, version, e, sourceAddress);
        }
        return new ContentDownload(content, version.Id.Value, version.BlobHash.Value, node.Name.Value, version.Size, offset, length, range is not null);
    }

    /// <summary>Audits a referenced Blob that is not in the engine and builds the failure.</summary>
    internal async Task<BlobMissingException> BlobMissingAsync(CurrentPrincipal principal, Guid nodeId, FileVersion version, Exception error, string? sourceAddress)
    {
        // CancellationToken.None: a client that disconnects must not lose the audit entry of a Blob that is missing.
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.GcBlobMissing, AuditOutcome.Failed,
            nodeId, null, new Dictionary<string, string> { ["hash"] = version.BlobHash.Value, ["versionId"] = version.Id.Value.ToString() }, sourceAddress), CancellationToken.None);
        return new BlobMissingException(version.BlobHash.Value, version.Id.Value, error);
    }

    /// <summary>The Versions of a File, newest first (the order key of storage.md 2.4), in one query: nothing is resolved per Version. Needs <c>history</c>.</summary>
    public async Task<IReadOnlyList<FileVersionView>> ListVersionsAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.History, nodeId, sourceAddress, ct);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has Versions.");
        return (await versions.ListAsync(node.Id, ct))
            .Select(v => new FileVersionView(v.Id.Value, v.Size, v.SourceMTime, v.UploadedAt,
                new VersionAuthorView(v.UploadedBy.Type.ToString().ToLowerInvariant(), v.UploadedBy.Id, v.UploadedBy.OwnerUserId.Value),
                v.DeviceId?.Value, v.IsCurrent, v.RestoredFromVersionId?.Value))
            .ToList();
    }

    /// <summary>Resolves a single range against the size (RFC 9110 14.1.2). A range that starts past the end, a zero suffix or any range of an empty Version is not satisfiable.</summary>
    private static (long Offset, long Length) Resolve(ContentRangeRequest range, long size, string fileName)
    {
        long first, last;
        if (range.SuffixLength is { } suffix)
        {
            if (suffix <= 0 || size == 0)
                throw NotSatisfiable(size, fileName);
            first = Math.Max(0, size - suffix);
            last = size - 1;
        }
        else
        {
            first = range.First ?? throw new ArgumentException("A range has a first byte or a suffix.", nameof(range));
            if (first >= size)
                throw NotSatisfiable(size, fileName);
            last = Math.Min(range.Last ?? size - 1, size - 1);
            if (last < first)
                throw NotSatisfiable(size, fileName);
        }
        return (first, last - first + 1);
    }

    private static RangeNotSatisfiableException NotSatisfiable(long size, string fileName) => new(size, fileName);

    private async Task RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
    }
}
