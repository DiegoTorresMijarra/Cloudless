using System.Text;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>Whether a local name can travel in the protocol (agente-pc.md 4.5). Names are measured in NFC and sent as they are.</summary>
internal static class ProtocolPath
{
    private const int MaxNameChars = 255;

    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    public static bool IsValidName(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsControl(name[i]))
                return false;
            if (!char.IsSurrogate(name[i]))
                continue;
            if (i + 1 >= name.Length || !char.IsSurrogatePair(name[i], name[i + 1]))
                return false;
            i++;
        }

        return name.Length > 0 && name.Normalize(NormalizationForm.FormC).Length <= MaxNameChars;
    }

    /// <summary>The path must be made of valid names.</summary>
    public static bool IsWithin(string relativePath, ScanLimits limits) =>
        relativePath.AsSpan().Count('/') < limits.PathMaxSegments
        && relativePath.Normalize(NormalizationForm.FormC).Length <= limits.PathMaxChars;
}
