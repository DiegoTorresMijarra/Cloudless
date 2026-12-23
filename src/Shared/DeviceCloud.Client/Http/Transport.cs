using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DeviceCloud.Client.Http;

/// <summary>
/// The system validation, plus the extra root for the configured hosts (cliente-dotnet.md 3). Nothing here can turn validation off.
/// </summary>
internal static class Transport
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    public static SocketsHttpHandler Create(IReadOnlyList<Uri> servers, X509Certificate2? extraRoot)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        if (extraRoot is not null)
        {
            var hosts = servers.Select(s => s.IdnHost).ToHashSet(StringComparer.OrdinalIgnoreCase);
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                errors == SslPolicyErrors.None
                // Only an untrusted chain can be repaired by the extra root: a wrong name or a missing certificate cannot.
                || errors == SslPolicyErrors.RemoteCertificateChainErrors
                && sender is SslStream stream && hosts.Contains(stream.TargetHostName)
                && certificate is X509Certificate2 leaf && EndsIn(leaf, chain, extraRoot);
        }
        return handler;
    }

    private static bool EndsIn(X509Certificate2 leaf, X509Chain? presented, X509Certificate2 root)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid(ServerAuthentication));
        foreach (var element in presented?.ChainElements ?? Enumerable.Empty<X509ChainElement>())
            chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        return chain.Build(leaf);
    }
}
