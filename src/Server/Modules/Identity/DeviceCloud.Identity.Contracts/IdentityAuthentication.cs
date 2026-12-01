namespace DeviceCloud.Identity.Contracts;

/// <summary>
/// Names shared by the login endpoint (inbound adapter), the Host that registers the scheme and the authorization server
/// adapter that reads the cookie (identity.md 6.2). The cookie only proves a recent password login to <c>/connect/authorize</c>;
/// it is never a credential for the API.
/// </summary>
public static class IdentityAuthentication
{
    public const string LoginCookieScheme = "DeviceCloud.Login";

    /// <summary><c>__Host-</c> prefix: Secure, Path=/ and no Domain are enforced by the browser.</summary>
    public const string LoginCookieName = "__Host-dc.auth";

    public static readonly TimeSpan LoginCookieLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Grant type of <c>/connect/token</c> with which an agent exchanges a Device link code for its credential (issue 0028).</summary>
    public const string DeviceLinkCodeGrantType = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    public const string PwaClientId = "devicecloud-pwa";

    /// <summary>Page of the PWA the authorize endpoint sends the browser to when there is no valid cookie.</summary>
    public const string LoginPagePath = "/login";

    /// <summary>Query parameter of the login page that carries the original authorize path and query.</summary>
    public const string LoginRequestParameter = "request";
}
