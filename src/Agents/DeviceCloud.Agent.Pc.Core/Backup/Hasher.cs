using System.Buffers;
using System.Security.Cryptography;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>The content of a file as it was read, or why it could not be. Neither one: the file is gone.</summary>
internal sealed record HashOutcome(FsEntry? Entry = null, string? Sha256 = null, string? IssueCode = null);

/// <summary>Hashes a file that nobody is changing while it is read (agente-pc.md 4.4).</summary>
internal sealed class Hasher(IFileSystem files, long maxFileBytes, int attempts)
{
    private const int BufferBytes = 1 << 20;

    public async Task<HashOutcome> HashAsync(LocalPath path, CancellationToken ct)
    {
        try
        {
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                var before = await files.StatAsync(path, ct);
                if (before is not { Type: FsEntryType.File })
                    return Gone(path);
                if (before.Size > maxFileBytes)
                    return new HashOutcome(IssueCode: ClientIssueCodes.TooLarge);

                var (sha256, length) = await ReadAsync(path, ct);
                if (sha256 is null)
                    return new HashOutcome(IssueCode: ClientIssueCodes.TooLarge);

                var after = await files.StatAsync(path, ct);
                if (after is not null && length == after.Size && after.Size == before.Size
                    && after.LastWriteTimeUtc == before.LastWriteTimeUtc && after.FileId == before.FileId)
                    return new HashOutcome(after, sha256);
            }

            return new HashOutcome(IssueCode: ClientIssueCodes.FileChanging);
        }
        catch (FileLockedException)
        {
            return new HashOutcome(IssueCode: ClientIssueCodes.FileLocked);
        }
        catch (UnsafePathException)
        {
            return new HashOutcome(IssueCode: ClientIssueCodes.SymlinkSkipped);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return Gone(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new HashOutcome(IssueCode: ClientIssueCodes.Unreadable);
        }
    }

    /// <summary>A name that could not be decoded (U+FFFD) does not lead back to its file; any other one was deleted.</summary>
    private static HashOutcome Gone(LocalPath path) => new(
        IssueCode: path.Name.Contains('\uFFFD', StringComparison.Ordinal) ? ClientIssueCodes.InvalidName : null);

    /// <summary>A null hash means the file grew past the limit while it was read.</summary>
    private async Task<(string? Sha256, long Length)> ReadAsync(LocalPath path, CancellationToken ct)
    {
        await using var file = await files.OpenReadAsync(path, ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            long length = 0;
            int read;
            while ((read = await file.Content.ReadAsync(buffer.AsMemory(0, BufferBytes), ct)) > 0)
            {
                length += read;
                if (length > maxFileBytes)
                    return (null, length);
                hash.AppendData(buffer, 0, read);
            }

            return (Convert.ToHexStringLower(hash.GetHashAndReset()), length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
