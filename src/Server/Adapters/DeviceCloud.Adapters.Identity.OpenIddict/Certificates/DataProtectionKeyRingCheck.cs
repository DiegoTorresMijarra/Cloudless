using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DeviceCloud.Adapters.Identity.OpenIddict.Certificates;

/// <summary>
/// The ring cannot be opened with the mounted certificates; the Host must not start (ADR-0046 point 5, issue 0448).
/// <see cref="Code"/> is the error code; the message carries the thumbprints involved and points to <c>deploy/README.md</c>.
/// </summary>
public sealed class DataProtectionKeyRingException(string code, string detail)
    : Exception($"{code}: {detail} Nothing was changed in the ring. See deploy/README.md, section \"Certificado del anillo\".")
{
    public const string UnencryptedKey = "key_ring_unencrypted_key";
    public const string CertificateMismatch = "key_ring_certificate_mismatch";
    public const string Missing = "key_ring_missing";
    public const string Unreachable = "key_ring_unreachable";

    public string Code { get; } = code;
}

/// <summary>The certificates loaded at composition time: the current one encrypts new keys; all of them decrypt.</summary>
internal sealed record DataProtectionCertificates(X509Certificate2 Current, IReadOnlyList<X509Certificate2> Previous)
{
    public IEnumerable<X509Certificate2> All => Previous.Prepend(Current);
}

/// <summary>
/// Checks the whole Data Protection ring before any hosted service starts and before anything uses Data Protection
/// (<see cref="IHostedLifecycleService.StartingAsync"/> runs before every <c>StartAsync</c>, ADR-0046 point 5). Data Protection
/// silently discards a key it cannot decrypt and creates another on first use; this check turns that into a refusal to start:
/// <list type="bullet">
/// <item>every key carries an <c>encryptedSecret</c> of <c>CertificateXmlEncryptor</c> (<c>key_ring_unencrypted_key</c>);</item>
/// <item>the thumbprint of every key is among the mounted certificates and its descriptor decrypts (<c>key_ring_certificate_mismatch</c>);</item>
/// <item>the ring is not empty when OpenIddict keys are stored (<c>key_ring_missing</c>).</item>
/// </list>
/// It only reads. A database without the tables yet (first start) passes. It is registered always, also with
/// <c>ApplyMigrationsOnStartup = false</c>, and it fails closed: a database that cannot be reached stops the Host with
/// <c>key_ring_unreachable</c> (host, port and database, never the password), because the ring could not be checked (final review of E1).
/// </summary>
internal sealed class DataProtectionKeyRingCheck(
    IServiceScopeFactory scopes, IServiceProvider services, DataProtectionCertificates certificates, ILogger<DataProtectionKeyRingCheck> logger)
    : IHostedLifecycleService
{
    // CertificateXmlEncryptor produces EncryptedXmlInfo with this decryptor and the certificate in X509Data (KeyInfoX509Data).
    private const string CertificateDecryptor = "Microsoft.AspNetCore.DataProtection.XmlEncryption.EncryptedXmlDecryptor";

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        RingState? state;
        try
        {
            state = await ReadAsync(cancellationToken);
        }
        catch (Exception e) when (IsConnectionFailure(e))
        {
            throw Unreachable(e);
        }

        if (state is null)
        {
            logger.LogInformation("Data Protection ring not created yet (first start).");
            LogCertificates(new HashSet<string>());
            return;
        }

        Check(state);
        ForceDescriptors();
        LogCertificates(state.Keys.Select(k => k.Thumbprint!).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private sealed record RingKey(string Id, string? Thumbprint);

    private sealed record RingState(IReadOnlyList<RingKey> Keys, bool ServerKeysStored);

    /// <summary>The keys of the ring and whether OpenIddict keys exist; null when the tables do not exist yet.</summary>
    private async Task<RingState?> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OidcDbContext>();
        try
        {
            var rows = await db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml).ToListAsync(ct);
            var serverKeys = await db.ServerKeys.AsNoTracking().AnyAsync(ct);
            return new RingState(rows.Select(Inspect).OfType<RingKey>().ToList(), serverKeys);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return null;
        }
    }

    /// <summary>A <c>key</c> element with the thumbprint of its certificate (null when it is not encrypted with one); null for other elements (revocations).</summary>
    private static RingKey? Inspect(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return new RingKey("(empty row)", null);
        XElement element;
        try
        {
            element = XElement.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return new RingKey("(unreadable row)", null);
        }

        if (element.Name.LocalName != "key")
            return null;
        var id = element.Attribute("id")?.Value ?? "(no id)";
        var secret = element.Descendants().FirstOrDefault(e => e.Name.LocalName == "encryptedSecret");
        if (secret?.Attribute("decryptorType")?.Value is not { } decryptor
            || !decryptor.StartsWith(CertificateDecryptor + ",", StringComparison.Ordinal) && decryptor != CertificateDecryptor)
            return new RingKey(id, null);
        var raw = secret.Descendants().FirstOrDefault(e => e.Name.LocalName == "X509Certificate")?.Value;
        if (raw is null)
            return new RingKey(id, null);
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(raw.Trim()));
            return new RingKey(id, certificate.Thumbprint);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return new RingKey(id, null);
        }
    }

    private void Check(RingState state)
    {
        var unencrypted = state.Keys.Where(k => k.Thumbprint is null).Select(k => k.Id).ToList();
        if (unencrypted.Count > 0)
            throw new DataProtectionKeyRingException(DataProtectionKeyRingException.UnencryptedKey,
                $"the ring has {unencrypted.Count} key(s) not encrypted with a certificate ({string.Join(", ", unencrypted)}); a key in clear text must never exist.");

        if (state.Keys.Count == 0)
        {
            if (state.ServerKeysStored)
                throw new DataProtectionKeyRingException(DataProtectionKeyRingException.Missing,
                    "the ring is empty but the OpenIddict keys it protected are stored: the ring was deleted, and the secrets it protected can no longer be read.");
            return;
        }

        var mounted = Mounted();
        var expected = state.Keys.Select(k => k.Thumbprint!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var unknown = expected.Where(t => !mounted.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            throw Mismatch($"the ring keys are encrypted with certificate(s) {string.Join(", ", expected)} and {string.Join(", ", unknown)} is not mounted.");
    }

    /// <summary>Decrypts every key once, through the configured decryptors, so a key that does not open is reported here and never replaced.</summary>
    private void ForceDescriptors()
    {
        var keyManager = services.GetRequiredService<IKeyManager>(); // reads only: creating keys is the job of the key ring provider
        foreach (var key in keyManager.GetAllKeys())
        {
            try
            {
                _ = key.Descriptor;
            }
            catch (Exception e)
            {
                throw Mismatch($"the key {key.KeyId} cannot be decrypted with the mounted certificates ({e.GetType().Name}: {e.Message}).");
            }
        }
    }

    private DataProtectionKeyRingException Mismatch(string detail) =>
        new(DataProtectionKeyRingException.CertificateMismatch,
            $"{detail} Mounted: current {certificates.Current.Thumbprint}" +
            (certificates.Previous.Count == 0 ? ", no previous ones." : $", previous {string.Join(", ", certificates.Previous.Select(c => c.Thumbprint))}.") +
            " Mount the certificate that encrypted the ring (DataProtection:CertificatePath or DataProtection:PreviousCertificatePaths).");

    private DataProtectionKeyRingException Unreachable(Exception e)
    {
        using var scope = scopes.CreateScope();
        var b = new NpgsqlConnectionStringBuilder(scope.ServiceProvider.GetRequiredService<OidcDbContext>().Database.GetConnectionString());
        return new DataProtectionKeyRingException(DataProtectionKeyRingException.Unreachable,
            $"cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to check the Data Protection ring, so the Host does not start. " +
            $"Check ConnectionStrings:DeviceCloud and that the database is running. Cause: {(e.InnerException ?? e).Message}");
    }

    private List<string> Mounted() => certificates.All.Select(c => c.Thumbprint).ToList();

    private void LogCertificates(IReadOnlySet<string> used)
    {
        var current = certificates.Current;
        logger.LogInformation("Data Protection ring encrypted with certificate {Thumbprint}, which expires on {NotAfter} (expiry has no effect)",
            current.Thumbprint, current.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        foreach (var previous in certificates.Previous.Where(p => !used.Contains(p.Thumbprint)))
            logger.LogWarning("Previous Data Protection certificate {Thumbprint} is used by no key of the ring: it could be retired", previous.Thumbprint);
    }

    private static bool IsConnectionFailure(Exception e) =>
        e is NpgsqlException and not PostgresException or System.Net.Sockets.SocketException or TimeoutException
        || e.InnerException is NpgsqlException and not PostgresException or System.Net.Sockets.SocketException;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
