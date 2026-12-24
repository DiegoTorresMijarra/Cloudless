using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>Removes tokens, codes and authorization headers from a line before it is logged.</summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";

    public static string Redact(string text) => Jwt().Replace(Named().Replace(Bearer().Replace(text, "$1" + Mask), "$1" + Mask), Mask);

    [GeneratedRegex("""(bearer\s+)[^\s"',;]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex("""((?:refresh_token|access_token|id_token|device_code|client_secret|password|refreshToken|accessToken)["']?\s*[=:]\s*["']?)[^\s"'&,;}]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    [GeneratedRegex(@"eyJ[\w-]+\.[\w-]+\.[\w-]*")]
    private static partial Regex Jwt();
}
