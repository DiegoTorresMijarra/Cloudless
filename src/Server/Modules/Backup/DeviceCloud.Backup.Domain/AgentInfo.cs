using System.Text.RegularExpressions;

namespace DeviceCloud.Backup.Domain;

/// <summary>The program that talks for a Device, read from <c>DeviceCloud-Agent: product/version (os; arch)</c> (protocolo-backup.md 8.2).</summary>
public sealed partial record AgentInfo(string Product, string Version, string Os, string Arch)
{
    public const int MaxHeaderLength = 128;

    // SemVer 2.0 without build metadata: no leading zeros in numbers, no empty pre-release identifiers.
    private const string Number = "(?:0|[1-9][0-9]*)";
    private const string Identifier = "(?:" + Number + "|[0-9]*[A-Za-z-][0-9A-Za-z-]*)";
    private const string SemVer = Number + @"\." + Number + @"\." + Number + @"(?:-" + Identifier + @"(?:\." + Identifier + ")*)?";

    [GeneratedRegex(@"^(?<product>devicecloud-agent-pc|devicecloud-android)/(?<version>" + SemVer + @") \((?<os>windows|linux|android); (?<arch>x64|arm64|arm|x86)\)\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    /// <summary>Null for a header that is absent or malformed.</summary>
    public static AgentInfo? Parse(string? header)
    {
        if (header is null || header.Length > MaxHeaderLength) return null;
        var match = Header().Match(header);
        if (!match.Success) return null;
        var (product, arch) = (match.Groups["product"].Value, match.Groups["arch"].Value);
        // The 32 bit architectures are those of the Android app only (protocolo-backup.md 16.1).
        if (arch is "arm" or "x86" && product != "devicecloud-android") return null;
        return new AgentInfo(product, match.Groups["version"].Value, match.Groups["os"].Value, arch);
    }
}
