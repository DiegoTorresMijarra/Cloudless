using System.Text;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// How the server tells two names apart: NFC and invariant upper case, the rule of <c>NodeName.Normalize</c> in the
/// Storage domain, which Backup applies to each segment of a relative path. Two paths with the same key are one Node.
/// </summary>
internal static class ServerName
{
    public static string KeyOf(string nameOrPath)
    {
        try
        {
            return nameOrPath.Normalize(NormalizationForm.FormC).ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            // Not valid Unicode: the server takes it for no other name.
            return nameOrPath;
        }
    }
}
