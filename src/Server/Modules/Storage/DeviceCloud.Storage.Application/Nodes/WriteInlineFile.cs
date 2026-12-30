#pragma warning disable CS9113 // skeleton
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Where the content goes (storage.md 14.1).</summary>
public sealed record InlineWriteRequest(Guid ParentId, string Name, NamePolicy NamePolicy);

/// <summary>The content already stored as a Blob by <see cref="WriteInlineFile.StoreAsync"/>.</summary>
public sealed record StoredContent(string Sha256, long Size);

public abstract record InlineWriteResult
{
    public sealed record Written(Guid NodeId, Guid VersionId, string FinalName, bool IsCurrent, bool ReplacedWithoutVersioning) : InlineWriteResult;

    public sealed record ConfirmationRequired(string Summary, int AffectedVersions) : InlineWriteResult;
}

/// <summary>Use case <c>WriteInlineFile</c> (storage.md 14.1).</summary>
public sealed class WriteInlineFile(StorageIngestion ingestion)
{
    public const long DefaultMaxBytes = 10 * 1024 * 1024;

    public Task<InlineWriteResult> WriteAsync(CurrentPrincipal principal, InlineWriteRequest request, ReadOnlyMemory<byte> content, bool confirm,
        string? sourceAddress, CancellationToken ct, long maxBytes = DefaultMaxBytes) =>
        Task.FromResult<InlineWriteResult>(new InlineWriteResult.Written(Guid.Empty, Guid.Empty, "", false, false));

    public Task<StoredContent> StoreAsync(CurrentPrincipal principal, InlineWriteRequest request, ReadOnlyMemory<byte> content,
        string? sourceAddress, CancellationToken ct, long maxBytes = DefaultMaxBytes) =>
        Task.FromResult(new StoredContent("", 0));
}
