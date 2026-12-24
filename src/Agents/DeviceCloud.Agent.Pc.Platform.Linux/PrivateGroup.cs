using System.Globalization;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>
/// Whether a group is private to a user, read from <c>passwd</c> and <c>group</c>. It errs towards "no": an account that
/// only another name service knows (LDAP, SSSD) cannot be vouched for.
/// </summary>
internal static class PrivateGroup
{
    public static bool Is(uint group, uint user, string passwdPath, string groupPath)
    {
        if (Entries(passwdPath) is not { } accounts || Entries(groupPath) is not { } groups)
            return false;
        var id = Text(group);
        // passwd is name:x:uid:gid:…; group is name:x:gid:member,member.
        var self = accounts.FirstOrDefault(a => a.Length > 3 && a[2] == Text(user));
        if (self is null || self[3] != id || accounts.Any(a => a.Length > 3 && a[3] == id && a[0] != self[0]))
            return false;

        var entries = groups.Where(g => g.Length > 3 && g[2] == id).ToList();
        return entries.Count > 0 && entries.All(g =>
            g[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(m => m == self[0]));
    }

    private static string Text(uint id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Null if the file cannot be read.</summary>
    private static List<string[]>? Entries(string path)
    {
        try
        {
            return File.ReadLines(path).Where(l => !l.StartsWith('#')).Select(l => l.Split(':')).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
