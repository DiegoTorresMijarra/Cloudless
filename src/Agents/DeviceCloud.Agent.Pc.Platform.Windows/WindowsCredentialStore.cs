using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary><c>credential.bin</c>, protected with DPAPI for the current user (agente-pc.md 7.4).</summary>
/// <param name="note">Receives what was repaired; never anything of the credential.</param>
public sealed class WindowsCredentialStore(LocalPath folder, Action<string>? note = null) : ICredentialStore
{
    /// <summary>The fixed entropy of the product: it keeps the blob apart from others of the same user.</summary>
    internal const string Entropy = "DeviceCloud.Agent.Credential.v1";

    private const string FileName = "credential.bin";

    private static byte[] EntropyBytes => Encoding.UTF8.GetBytes(Entropy);

    private LocalPath CredentialPath => folder.Append(FileName);

    /// <summary>Runs right after the temporary file is written, for tests.</summary>
    internal Action<string>? TemporaryCreated { get; set; }

    public async Task<StoredCredential?> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = CredentialPath;
        byte[] protectedBytes;
        try
        {
            // A link means someone else decides what is read.
            if (File.GetAttributes(path.Value).HasFlag(FileAttributes.ReparsePoint))
                throw new UnsafePathException(path, UnsafePathReason.Link);

            // Delete sharing lets a concurrent save replace the file.
            await using var stream = new FileStream(
                path.Value, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            protectedBytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(protectedBytes, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        byte[]? clear = null;
        StoredCredential? credential;
        try
        {
            clear = ProtectedData.Unprotect(protectedBytes, EntropyBytes, DataProtectionScope.CurrentUser);
            credential = JsonSerializer.Deserialize(clear, WindowsCredentialJson.Default.StoredCredential);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            // Without the inner exception: it may quote the content.
            throw Undecodable(path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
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
        var directory = Directory.CreateDirectory(folder.Value);
        if (Exposure(directory.GetAccessControl()) is not null)
            Close(directory);

        var clear = JsonSerializer.SerializeToUtf8Bytes(credential, WindowsCredentialJson.Default.StoredCredential);
        byte[] protectedBytes;
        try
        {
            protectedBytes = ProtectedData.Protect(clear, EntropyBytes, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }

        var temporary = folder.Append($".credential-{RandomNumberGenerator.GetHexString(16, lowercase: true)}.tmp").Value;
        var moved = false;
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(protectedBytes, ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            TemporaryCreated?.Invoke(temporary);
            var destination = new FileInfo(CredentialPath.Value);
            if (destination.Exists && destination.Attributes.HasFlag(FileAttributes.ReparsePoint))
                destination.Delete();

            // Replace needs a destination. Without a backup name no copy of the old credential stays.
            if (File.Exists(CredentialPath.Value))
                File.Replace(temporary, CredentialPath.Value, destinationBackupFileName: null);
            else
                File.Move(temporary, CredentialPath.Value);
            moved = true;
        }
        finally
        {
            if (!moved)
                File.Delete(temporary);
        }
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Directory.Exists(folder.Value))
            File.Delete(CredentialPath.Value);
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
        var directory = new DirectoryInfo(folder.Value);
        if (!directory.Exists)
            return secure;

        var folderSecurity = directory.GetAccessControl();
        if (!IsOwn(folderSecurity))
            return Insecure(CredentialStoreIssue.NotOwnedByUser, folder);

        var file = new FileInfo(CredentialPath.Value);
        if (file.Exists && !IsOwn(file.GetAccessControl()))
            return Insecure(CredentialStoreIssue.NotOwnedByUser, CredentialPath);
        if (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return Insecure(CredentialStoreIssue.WritableByOthers, CredentialPath);

        var folderIssue = Exposure(folderSecurity);
        if (folderIssue is not null)
        {
            // Closed now, but others could have been inside: the caller decides.
            TryClose(directory);
            file.Refresh();
            if (file.Exists && Exposure(file.GetAccessControl()) is not null)
                TryClose(file);
            return Insecure(folderIssue.Value, folder);
        }

        if (file.Exists && Exposure(file.GetAccessControl()) is { } fileIssue)
        {
            if (!TryClose(file))
                return Insecure(fileIssue, CredentialPath);
            note?.Invoke($"Permisos de '{CredentialPath}' corregidos: solo tu usuario, SYSTEM y los administradores.");
        }

        return secure;
    }

    /// <summary>What an elevated process creates belongs to its default owner, the Administrators group.</summary>
    private static bool IsOwn(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = security.GetOwner(typeof(SecurityIdentifier));
        return owner is not null && (owner.Equals(identity.User) || owner.Equals(identity.Owner));
    }

    private static CredentialStoreIssue? Exposure(FileSystemSecurity security)
    {
        CredentialStoreIssue? worst = null;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
                continue;

            var issue = WindowsAccess.Exposure(rule.IdentityReference.Value, unchecked((uint)rule.FileSystemRights));
            if (issue == CredentialStoreIssue.WritableByOthers)
                return issue;
            worst ??= issue;
        }

        return worst;
    }

    private static bool TryClose(FileSystemInfo target)
    {
        try
        {
            Close(target);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>A protected ACL for this user, SYSTEM and Administrators; a folder passes it on.</summary>
    private static void Close(FileSystemInfo target)
    {
        using var identity = WindowsIdentity.GetCurrent();
        FileSystemSecurity security = target is DirectoryInfo ? new DirectorySecurity() : new FileSecurity();
        var inheritance = target is DirectoryInfo
            ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
            : InheritanceFlags.None;

        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[]
        {
            identity.User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        }

        if (target is DirectoryInfo directory)
            directory.SetAccessControl((DirectorySecurity)security);
        else
            ((FileInfo)target).SetAccessControl((FileSecurity)security);
    }

    private static CredentialStoreHealth Insecure(CredentialStoreIssue issue, LocalPath path) =>
        new(CredentialStoreStatus.Insecure, issue, path);

    private static InvalidDataException Undecodable(LocalPath path) => new($"The credential cannot be decoded: {path}");
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredCredential))]
internal sealed partial class WindowsCredentialJson : JsonSerializerContext;
