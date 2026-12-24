using System.Security.AccessControl;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Files and folders for this user, SYSTEM and Administrators only.</summary>
internal static class WindowsPrivateAccess
{
    public static DirectorySecurity NewFolder()
    {
        var security = new DirectorySecurity();
        Restrict(security, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        return security;
    }

    public static FileSecurity NewFile()
    {
        var security = new FileSecurity();
        Restrict(security, InheritanceFlags.None);
        return security;
    }

    /// <summary>Replaces the ACL of an existing one with a protected one; a folder passes it on.</summary>
    public static void Close(FileSystemInfo target)
    {
        if (target is DirectoryInfo directory)
            directory.SetAccessControl(NewFolder());
        else
            ((FileInfo)target).SetAccessControl(NewFile());
    }

    /// <summary>What another user can do with it, or null.</summary>
    public static CredentialStoreIssue? Exposure(FileSystemSecurity security)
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

    private static void Restrict(FileSystemSecurity security, InheritanceFlags inheritance)
    {
        using var identity = WindowsIdentity.GetCurrent();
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
    }
}
