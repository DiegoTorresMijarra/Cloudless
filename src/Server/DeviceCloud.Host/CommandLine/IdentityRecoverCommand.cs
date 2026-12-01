using System.Globalization;
using DeviceCloud.Audit.Infrastructure;
using DeviceCloud.Host.Identity;
using DeviceCloud.Identity.Application.Recovery;
using DeviceCloud.Identity.Domain.Errors;
using DeviceCloud.Identity.Infrastructure;
using DeviceCloud.Identity.Infrastructure.Settings;

namespace DeviceCloud.Host.CommandLine;

/// <summary>
/// <c>identity recover --user &lt;nombre&gt; [--public-url &lt;url&gt;]</c> (issue 0040, Q32): out-of-band recovery of a superadmin. It
/// registers Identity (persistence and use cases) and Audit, without migrations, OpenIddict or the installation certificate, and
/// runs <see cref="RecoverAccess"/>. The link goes to standard output only; the log line says that a recovery happened, never the link.
/// </summary>
internal sealed class IdentityRecoverCommand : IHostCommand
{
    private const string UserOption = "user";
    private const string PublicUrlOption = "public-url";

    public string Group => "identity";
    public string Name => "recover";
    public string Usage => "identity recover --user <nombre> [--public-url <url>]";
    public string Description => "Desbloquea a un superadmin y escribe un enlace de restablecimiento de contraseña en la salida estándar.";
    public IReadOnlyList<HostCommandOption> Options { get; } = [new(UserOption, Required: true), new(PublicUrlOption, Required: false)];

    public void Configure(IHostApplicationBuilder builder, HostCommandOptions options)
    {
        var connectionString = builder.Configuration.GetConnectionString(IdentityHostExtensions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new HostCommandException(
                $"Falta la cadena de conexión ConnectionStrings:{IdentityHostExtensions.ConnectionStringName} (variable ConnectionStrings__{IdentityHostExtensions.ConnectionStringName}).");

        // The schema is the one the server migrated: the command never migrates.
        builder.Services.AddIdentityModule(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = false;
        });
        builder.Services.Configure<IdentityOptions>(builder.Configuration.GetSection(IdentityOptions.SectionName));
        builder.Services.AddAuditModule(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = false;
        });
    }

    public async Task<int> RunAsync(IServiceProvider services, HostCommandOptions options, IHostCommandOutput output, CancellationToken ct)
    {
        var userName = options.Required(UserOption);
        var publicUrl = options.Optional(PublicUrlOption);
        var logger = services.GetRequiredService<ILogger<IdentityRecoverCommand>>();

        var result = await services.GetRequiredService<RecoverAccess>().ExecuteAsync(userName, publicUrl, ct);
        if (!result.Succeeded)
        {
            logger.LogWarning("Out-of-band recovery refused: {Code}", result.ErrorCode);
            output.WriteError(Describe(result.ErrorCode!, userName, publicUrl));
            return HostCommandLine.Failure;
        }

        var link = result.Link!;
        logger.LogInformation("Out-of-band recovery of superadmin {UserName}: unlocked and password reset link issued (written to standard output only)",
            userName);
        output.WriteResult($"Superadmin «{userName}» desbloqueado. Enlace de restablecimiento de contraseña (caduca el {link.ExpiresAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC):");
        output.WriteResult(link.Url);
        return HostCommandLine.Success;
    }

    private static string Describe(string code, string userName, string? publicUrl) => code switch
    {
        IdentityErrorCodes.UserNotFound => $"Error ({code}): no existe ningún usuario «{userName}».",
        IdentityErrorCodes.UserNotSuperadmin =>
            $"Error ({code}): la recuperación es solo para superadmin y «{userName}» no lo es. Un administrador puede enviarle un enlace de restablecimiento desde la administración de usuarios.",
        IdentityErrorCodes.UserNotActive => $"Error ({code}): el superadmin «{userName}» no está activo.",
        IdentityErrorCodes.PublicUrlNotConfigured =>
            $"Error ({code}): «{publicUrl}» no es una de las URL públicas configuradas en Identity:PublicUrls.",
        _ => $"Error ({code}).",
    };
}
