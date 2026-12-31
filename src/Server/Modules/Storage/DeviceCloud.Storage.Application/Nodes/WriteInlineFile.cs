using System.Runtime.InteropServices;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using System.Security.Cryptography;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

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

    /// <summary>
    /// The direct write. Without <paramref name="confirm"/>, a write that would lose a Version answers <c>ConfirmationRequired</c> and stores
    /// nothing. The hash is computed here from the content: a caller cannot name a Blob it has not sent.
    /// </summary>
    public async Task<InlineWriteResult> WriteAsync(CurrentPrincipal principal, InlineWriteRequest request, ReadOnlyMemory<byte> content, bool confirm,
        string? sourceAddress, CancellationToken ct, long maxBytes = DefaultMaxBytes)
    {
        var (hash, plan) = await CheckAsync(principal, request, content, IsAi(principal), sourceAddress, ct, maxBytes);
        if (!confirm && plan.Lost.Count > 0)
            return Ask(plan.File!.Name.Value, plan.Lost.Count);
        await StoreBlobAsync(hash, content, ct);

        var lost = 0;
        var fileName = request.Name;
        try
        {
            return await ingestion.CommitInlineAsync(principal, request, hash, content.Length, IsAi(principal), locked =>
            {
                if (confirm || locked.Lost.Count == 0)
                    return;
                (lost, fileName) = (locked.Lost.Count, locked.File.Name.Value);
                throw new NodeException(NodeErrorCodes.ConfirmationRequired);
            }, ct);
        }
        catch (NodeException e) when (e.Code == NodeErrorCodes.ConfirmationRequired)
        {
            return Ask(fileName, lost);
        }
    }

    /// <summary>
    /// Stores the content of a write that waits for an approval (N9): the request of the approval carries only the hash and the size that this
    /// returns. It applies the refusals of the write of an AI first, so nothing refused is stored.
    /// </summary>
    public async Task<StoredContent> StoreAsync(CurrentPrincipal principal, InlineWriteRequest request, ReadOnlyMemory<byte> content,
        string? sourceAddress, CancellationToken ct, long maxBytes = DefaultMaxBytes)
    {
        var (hash, _) = await CheckAsync(principal, request, content, fromAi: true, sourceAddress, ct, maxBytes);
        await StoreBlobAsync(hash, content, ct);
        return new StoredContent(hash.Value, content.Length);
    }

    private async Task<(BlobHash, InlinePlan)> CheckAsync(CurrentPrincipal principal, InlineWriteRequest request, ReadOnlyMemory<byte> content,
        bool fromAi, string? sourceAddress, CancellationToken ct, long maxBytes)
    {
        if (content.Length > maxBytes)
            throw new NodeException(NodeErrorCodes.ContentTooLarge);
        var hash = new BlobHash(Convert.ToHexStringLower(SHA256.HashData(content.Span)));
        return (hash, await ingestion.CheckInlineAsync(principal, request, hash, content.Length, fromAi, sourceAddress, ct));
    }

    private async Task StoreBlobAsync(BlobHash hash, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        // Over the array of the caller when there is one: up to 10 MiB are not copied a second time.
        var bytes = MemoryMarshal.TryGetArray(content, out var segment) ? segment : new ArraySegment<byte>(content.ToArray());
        using var stream = new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false);
        switch (await ingestion.StoreBlobAsync(hash.Value, stream, content.Length, ct))
        {
            case BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent:
                return;
            case BlobStoreResult.Busy:
                throw new StorageBusyException("The content could not be stored now.");
            default:
                throw new NodeException(NodeErrorCodes.BlobUnavailable);
        }
    }

    internal static bool IsAi(CurrentPrincipal principal) =>
        principal.Type == DeviceCloud.Identity.Contracts.PrincipalType.Token || principal.SessionKind == SessionKind.OAuthClient;

    private static InlineWriteResult.ConfirmationRequired Ask(string fileName, int lost) => new(
        $"Sustituir el contenido de {DisplayText.Quote(fileName)} hará que se pierdan Versiones: {lost.ToString(System.Globalization.CultureInfo.InvariantCulture)}", lost);
}
