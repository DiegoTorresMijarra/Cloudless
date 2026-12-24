using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>Removes tokens, codes, URL passwords, authorization headers and tus metadata from a text before it is logged.</summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";

    public static string Redact(string text)
    {
        // The whole value of the header first: what follows its scheme is the secret, whatever the scheme.
        var masked = Header().Replace(text, "$1" + Mask);
        masked = Bearer().Replace(masked, "$1" + Mask);
        masked = Named().Replace(masked, "$1" + Mask);
        masked = UserInfo().Replace(masked, Mask + "@");
        return Jwt().Replace(masked, Mask);
    }

    [GeneratedRegex("""((?:authorization|upload-metadata)["']?\s*[=:]\s*)[^\r\n]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    [GeneratedRegex("""(bearer\s+)[^\s"',;]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex("""((?:refresh_token|access_token|id_token|device_code|client_secret|password|refreshToken|accessToken|link_code|linkCode)["']?\s*[=:]\s*["']?)[^\s"'&,;}]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    // "user:password@" in a URL, such as that of a proxy.
    [GeneratedRegex("""(?<=://)[^/\s"'?#:]*:[^/\s"'?#]*@""")]
    private static partial Regex UserInfo();

    // Three parts (JWS) or five (JWE, whose second may be empty).
    [GeneratedRegex(@"eyJ[\w-]*(?:\.[\w-]*){2,4}")]
    private static partial Regex Jwt();
}
