using System.Globalization;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;

namespace DeviceCloud.Host.CommandLine;

/// <summary>
/// <c>keyring create-certificate --out &lt;ruta&gt;</c> (issue 0448, ADR-0046 point 3): creates the installation certificate of the
/// Data Protection ring. It registers nothing (no Identity, no OpenIddict, no database, no certificate) and never overwrites a
/// file (<c>certificate_exists</c>). <c>deploy/init-secrets.sh</c> runs it once before the first <c>docker compose up</c>.
/// </summary>
internal sealed class KeyringCreateCertificateCommand : IHostCommand
{
    private const string OutOption = "out";

    public string Group => "keyring";
    public string Name => "create-certificate";
    public string Usage => "keyring create-certificate --out <ruta>";
    public string Description => "Genera el certificado del anillo de Data Protection (PFX sin contraseña, permisos 0400). Nunca sobrescribe un fichero.";
    public IReadOnlyList<HostCommandOption> Options { get; } = [new(OutOption, Required: true)];

    public void Configure(IHostApplicationBuilder builder, HostCommandOptions options)
    {
        // Nothing to register: the certificate is generated in memory and written to a file.
    }

    public Task<int> RunAsync(IServiceProvider services, HostCommandOptions options, IHostCommandOutput output, CancellationToken ct)
    {
        var path = Path.GetFullPath(options.Required(OutOption));
        var logger = services.GetRequiredService<ILogger<KeyringCreateCertificateCommand>>();
        CreatedDataProtectionCertificate created;
        try
        {
            created = DataProtectionCertificateFactory.Create(path, services.GetService<TimeProvider>());
        }
        catch (DataProtectionCertificateException e) when (e.Code == DataProtectionCertificateException.Exists)
        {
            output.WriteError($"Error ({e.Code}): {path} ya existe y nunca se sobrescribe. Si es el certificado de esta instalación, consérvalo; "
                              + "si quieres rotarlo, genera el nuevo en otra ruta (deploy/README.md, «Certificado del anillo»).");
            return Task.FromResult(HostCommandLine.Failure);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            output.WriteError($"Error: no se puede escribir {path}: {e.Message}");
            return Task.FromResult(HostCommandLine.Failure);
        }

        logger.LogInformation("Data Protection certificate created with thumbprint {Thumbprint}", created.Sha1Thumbprint);
        output.WriteResult($"Certificado del anillo creado en {created.Path} (RSA {DataProtectionCertificateFactory.KeySize}, {DataProtectionCertificateFactory.Subject}, permisos 0400).");
        output.WriteResult($"  Huella SHA-1 (la que guarda cada clave del anillo): {created.Sha1Thumbprint}");
        output.WriteResult($"  SHA-256 del fichero: {created.Sha256FileHash}");
        output.WriteResult($"  Caduca el {created.NotAfter.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} (la caducidad no impide cifrar ni descifrar).");
        output.WriteResult("Guarda ahora una copia fuera del servidor, en un gestor de contraseñas o en un soporte cifrado, y anota las huellas con ella. "
                           + "Nunca la guardes junto a los discos de export ni en la nube de la réplica. Sin este fichero el servidor no puede leer sus secretos.");
        return Task.FromResult(HostCommandLine.Success);
    }
}
