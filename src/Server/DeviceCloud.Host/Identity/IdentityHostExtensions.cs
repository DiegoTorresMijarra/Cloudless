using DeviceCloud.Adapters.Identity.OpenIddict;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Auth;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Setup;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Infrastructure;
using DeviceCloud.Identity.Infrastructure.Setup;
using DeviceCloud.Identity.Infrastructure.Settings;

namespace DeviceCloud.Host.Identity;

public static class IdentityHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Identity:ApplyMigrationsOnStartup";
    public const string CertificatePathKey = "DataProtection:CertificatePath";
    public const string PreviousCertificatePathsKey = "DataProtection:PreviousCertificatePaths";

    /// <summary>Policy scheme of the API: picks the handler by the prefix of the bearer (identity.md 6.1).</summary>
    public const string ApiAuthenticationScheme = "DeviceCloud";

    /// <summary>Prefix of the opaque API Tokens; the scheme that validates them arrives with the Tokens issue (0033).</summary>
    public const string OpaqueTokenPrefix = "dct_";

    /// <summary>
    /// Registers the Identity module (issue 0017). Without <c>ConnectionStrings:DeviceCloud</c> the module is not
    /// registered, so images and tests that run the Host without a database keep working until a later issue makes the
    /// database mandatory (decision of the agent). With a connection string, pending migrations are applied at startup
    /// unless <c>Identity:ApplyMigrationsOnStartup</c> is false; an unreachable database stops the Host with a clear message.
    /// </summary>
    public static WebApplicationBuilder AddIdentityModule(this WebApplicationBuilder builder)
    {
        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;

        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddIdentityModule(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        // Section "Identity" (environment variables Identity__...): settings of issue 0019, validated at startup.
        builder.Services.Configure<IdentityOptions>(builder.Configuration.GetSection(IdentityOptions.SectionName));
        if (applyMigrations)
            builder.Services.AddHostedService<IdentityMigrationHostedService>();
        // After the migrations (hosted services start in registration order): prints the installation code if needed.
        builder.Services.AddHostedService<InstallationCodeHostedService>();
        // Throws DataProtectionCertificateException (certificate_missing / certificate_invalid) before any hosted service
        // starts: Program turns it into a non-zero exit code. Required in every environment (ADR-0046, decision of the PM).
        builder.Services.AddOpenIddictIdentity(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
            o.DataProtectionCertificatePath = builder.Configuration[CertificatePathKey] is { Length: > 0 } path ? path : DataProtectionCertificateLoader.DefaultPath;
            o.DataProtectionPreviousCertificatePaths = builder.Configuration.GetSection(PreviousCertificatePathsKey).Get<string[]>() ?? [];
        });
        builder.Services.AddCurrentPrincipalAccessor();
        builder.Services.AddAuthentication(ApiAuthenticationScheme)
            .AddPolicyScheme(ApiAuthenticationScheme, "Device Cloud API", o =>
                // Opaque Tokens (OpaqueTokenPrefix) will forward to their own scheme (issue 0033); until then every bearer
                // is validated by OpenIddict, so a "dct_" token is simply a token that does not validate (401).
                o.ForwardDefaultSelector = _ => OpenIddictIdentity.ValidationScheme)
            // Proof of a recent password login, read only by /connect/authorize (identity.md 6.2). Never the scheme of the API.
            .AddCookie(IdentityAuthentication.LoginCookieScheme, o =>
            {
                o.Cookie.Name = IdentityAuthentication.LoginCookieName;
                o.Cookie.HttpOnly = true;
                o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.Path = "/";
                o.ExpireTimeSpan = IdentityAuthentication.LoginCookieLifetime;
                o.SlidingExpiration = false;
            });
        builder.Services.AddAuthorization();
        builder.Services.AddDeviceCloudRateLimiting();
        return builder;
    }

    /// <summary>Maps the REST endpoints of Identity (issue 0021: setup). A no-op when the module is not registered.</summary>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null)
            return app;
        app.UseRateLimiter(); // registered together with the module (AddDeviceCloudRateLimiting)
        // OpenIddict answers /.well-known/* and /connect/revoke from the authentication middleware.
        // Liveness and readiness are anonymous and must answer without PostgreSQL: the OpenIddict handler of the
        // authentication middleware loads the persisted server keys on its first request.
        app.UseWhen(context => !context.Request.Path.StartsWithSegments("/health"), branch => branch.UseAuthentication());
        // UseAuthentication inside the branch does not mark the main pipeline, and WebApplication would then add its own.
        ((IApplicationBuilder)app).Properties["__AuthenticationMiddlewareSet"] = true;
        app.UseAuthorization();
        app.MapOpenIddictIdentityEndpoints();
        app.MapSetupEndpoints();
        app.MapAuthEndpoints();
        app.MapUserAdminEndpoints();
        app.MapInvitationEndpoints();
        return app;
    }
}

/// <summary>
/// While the first start is pending, issues a new installation code on every start and prints it to standard output
/// (never through <c>ILogger</c>, Q23). If the database cannot be asked, the code is issued anyway: failing closed is
/// harmless, because <c>CompleteSetup</c> still refuses when the Installation exists.
/// </summary>
internal sealed class InstallationCodeHostedService(
    IServiceScopeFactory scopes, InstallationCodeStore store, IInstallationCodeOutput output, ILogger<InstallationCodeHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var completed = false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            completed = await scope.ServiceProvider.GetRequiredService<IInstallationRepository>().IsCompletedAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Could not check whether the first start was completed ({Error}); issuing an installation code anyway.", e.GetType().Name);
        }

        if (completed) return;
        output.Write(store.Issue());
        logger.LogInformation("First start pending: the installation code was written to the standard output of the server.");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        store.Invalidate();
        return Task.CompletedTask;
    }
}

/// <summary>Applies the Identity migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class IdentityMigrationHostedService(IdentityMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
