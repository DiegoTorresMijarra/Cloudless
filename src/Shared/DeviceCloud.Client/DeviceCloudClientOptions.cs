using System.Security.Cryptography.X509Certificates;

namespace DeviceCloud.Client;

/// <summary>cliente-dotnet.md 2. Only https URLs are accepted, plain http only towards the loopback.</summary>
public sealed record DeviceCloudClientOptions(
    IReadOnlyList<Uri> ServerUrls,
    string AgentProduct, string AgentVersion,
    string Platform, string Architecture,
    X509Certificate2? ExtraTrustedRoot,
    TimeSpan TokenRequestTimeout = default,
    double RateBudgetFraction = DeviceCloudClientOptions.DefaultRateBudgetFraction)
{
    public const double DefaultRateBudgetFraction = 0.8;

    public static readonly TimeSpan DefaultTokenRequestTimeout = TimeSpan.FromSeconds(4);

    internal TimeSpan EffectiveTokenRequestTimeout => TokenRequestTimeout > TimeSpan.Zero ? TokenRequestTimeout : DefaultTokenRequestTimeout;

    /// <summary>The URLs with a trailing slash, so that relative request paths keep the path prefix of the server.</summary>
    internal IReadOnlyList<Uri> ValidatedServerUrls()
    {
        if (ServerUrls is null || ServerUrls.Count == 0)
            throw new ArgumentException("At least one server URL is required.", nameof(ServerUrls));
        return ServerUrls.Select(ValidateServerUrl).ToArray();
    }

    internal static Uri ValidateServerUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || !(url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            throw new ArgumentException("The server URL must be https (http is only accepted for the loopback).", nameof(url));
        if (url.UserInfo.Length > 0 || url.Fragment.Length > 0 || url.Query.Length > 0)
            throw new ArgumentException("The server URL cannot carry user info, a query or a fragment.", nameof(url));
        return url.AbsolutePath.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");
    }
}
