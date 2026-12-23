using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary><c>credential.json</c> with mode 0600 in a 0700 folder (agente-pc.md 7.4).</summary>
/// <param name="note">Receives what was repaired; never anything of the credential.</param>
public sealed class LinuxCredentialStore(LocalPath folder, Action<string>? note = null) : ICredentialStore
{
    private const string FileName = "credential.json";

    private LocalPath CredentialPath => folder.Append(FileName);

    /// <summary>Runs right after the temporary file exists, for tests.</summary>
    internal Action<string>? TemporaryCreated { get; set; }

    public async Task<StoredCredential?> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = CredentialPath;
        var handle = Native.TryOpen(null, Native.Text(path.Value), Native.O_RDONLY | Native.O_NOFOLLOW, 0, out var errno);
        if (handle is null)
        {
            return errno switch
            {
                Native.ENOENT => null,
                Native.ELOOP => throw new UnsafePathException(path, UnsafePathReason.Link),
                _ => throw Native.Error(errno, path.Value),
            };
        }

        await using var stream = new FileStream(handle, FileAccess.Read);
        StoredCredential? credential;
        try
        {
            credential = await JsonSerializer
                .DeserializeAsync(stream, CredentialJson.Default.StoredCredential, ct)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Without the inner exception: it may quote the content.
            throw Undecodable(path);
        }

        return credential is { FormatVersion: StoredCredential.CurrentFormatVersion, RefreshToken.Length: > 0 }
            && credential.DeviceId != Guid.Empty && credential.ServerUrls is not null && credential.MachineId is not null
            ? credential
            : throw Undecodable(path);
    }

    public async Task SaveAsync(StoredCredential credential, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ct.ThrowIfCancellationRequested();
        PrivateFiles.EnsureFolder(folder);

        using var directory = OpenFolder();
        var name = $".credential-{RandomNumberGenerator.GetHexString(16, lowercase: true)}.tmp";
        var temporary = folder.Append(name).Value;
        var bytes = Native.Text(name);
        var handle = Native.Open(
            directory, bytes, Native.O_WRONLY | Native.O_CREAT | Native.O_EXCL | Native.O_NOFOLLOW, PrivateFiles.FileMode,
            temporary);
        var moved = false;
        try
        {
            await using (var stream = new FileStream(handle, FileAccess.Write))
            {
                TemporaryCreated?.Invoke(temporary);
                if (Native.FChmod(handle, PrivateFiles.FileMode) != 0)
                    throw Native.Error(Marshal.GetLastPInvokeError(), temporary);
                await JsonSerializer
                    .SerializeAsync(stream, credential, CredentialJson.Default.StoredCredential, ct)
                    .ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                Native.Sync(handle, temporary);
            }

            if (Native.RenameAt(directory, bytes, directory, Native.Text(FileName)) != 0)
                throw Native.Error(Marshal.GetLastPInvokeError(), CredentialPath.Value);
            moved = true;
            Native.Sync(directory, folder.Value);
        }
        finally
        {
            if (!moved)
                _ = Native.UnlinkAt(directory, bytes, 0);
        }
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(folder.Value))
            return Task.CompletedTask;

        using var directory = OpenFolder();
        if (Native.UnlinkAt(directory, Native.Text(FileName), 0) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            return errno == Native.ENOENT ? Task.CompletedTask : throw Native.Error(errno, CredentialPath.Value);
        }

        Native.Sync(directory, folder.Value);
        return Task.CompletedTask;
    }

    public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Check());
    }

    private CredentialStoreHealth Check()
    {
        var secure = new CredentialStoreHealth(CredentialStoreStatus.Secure);
        if (!Directory.Exists(folder.Value))
            return secure;

        using var directory = OpenFolder();
        var folderStat = Native.StatOf(directory, folder.Value);
        var user = Native.GetEuid();
        if (folderStat.Owner != user)
            return Insecure(CredentialStoreIssue.NotOwnedByUser, folder);

        var file = Native.TryStat(directory, Native.Text(FileName), out var errno);
        if (file is null && errno != Native.ENOENT)
            throw Native.Error(errno, CredentialPath.Value);
        if (file is not null)
        {
            if (file.Owner != user)
                return Insecure(CredentialStoreIssue.NotOwnedByUser, CredentialPath);

            // A link means someone else decides what is read.
            if (!file.IsFile)
                return Insecure(CredentialStoreIssue.WritableByOthers, CredentialPath);

            if ((file.Mode & 0x3F) != 0) // any permission of group or others
            {
                using var handle = Native.Open(
                    directory, Native.Text(FileName), Native.O_RDONLY | Native.O_NOFOLLOW, 0, CredentialPath.Value);
                if (Native.FChmod(handle, PrivateFiles.FileMode) != 0)
                    return Insecure(Issue(file.Mode), CredentialPath);
                note?.Invoke($"Permisos de '{CredentialPath}' corregidos a 0600.");
            }
        }

        if ((folderStat.Mode & 0x3F) == 0)
            return secure;

        // Closed now, but others could have been inside: the caller decides.
        _ = Native.FChmod(directory, PrivateFiles.FolderMode);
        return Insecure(Issue(folderStat.Mode), folder);
    }

    private SafeFileHandle OpenFolder() =>
        Native.Open(null, Native.Text(folder.Value), Native.O_RDONLY | Native.O_DIRECTORY, 0, folder.Value);

    private static CredentialStoreIssue Issue(int mode) =>
        (mode & 0x12) != 0 ? CredentialStoreIssue.WritableByOthers : CredentialStoreIssue.ReadableByOthers;

    private static CredentialStoreHealth Insecure(CredentialStoreIssue issue, LocalPath path) =>
        new(CredentialStoreStatus.Insecure, issue, path);

    private static InvalidDataException Undecodable(LocalPath path) => new($"The credential cannot be decoded: {path}");
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredCredential))]
internal sealed partial class CredentialJson : JsonSerializerContext;
