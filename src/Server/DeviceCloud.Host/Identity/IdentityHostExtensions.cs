using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Host.Settings;
using DeviceCloud.Jobs.Maintenance;
using System.Reflection;
using Microsoft.AspNetCore.RateLimiting;
using DeviceCloud.Adapters.Identity.OpenIddict;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Auth;
using DeviceCloud.Api.Devices;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Setup;
using DeviceCloud.Api.Tokens;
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
        builder.BindModuleOptions<IdentityOptions>(IdentityOptions.SectionName, new IdentitySettingCatalog());
        if (applyMigrations)
            builder.Services.AddHostedService<IdentityMigrationHostedService>();
        // After the migrations (hosted services start in registration order): prints the installation code if needed.
        builder.Services.AddHostedService<InstallationCodeHostedService>();
        // Daily purge of the spent proofs of reauthentication (issue 0311).
        builder.Services.AddHostedService<PurgeReauthenticationProofsJobService>();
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
                // A bearer with the prefix dc_ak_ or dc_ai_ is an opaque Token (issue 0030, identity.md 6.1); any other goes to OpenIddict.
                o.ForwardDefaultSelector = context => OpaqueTokenAuthentication.IsOpaqueTokenRequest(context)
                    ? OpaqueTokenAuthentication.Scheme
                    : OpenIddictIdentity.ValidationScheme)
            .AddOpaqueTokens()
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

    /// <summary>
    /// <c>grant_migration</c> (issue 0259). Called after <c>AddAuditModule</c>: hosted services start in registration order, and it needs
    /// the <c>oidc_*</c> migrations and the audit ones, because it writes an audit entry.
    /// </summary>
    public static WebApplicationBuilder AddClientGrantMigration(this WebApplicationBuilder builder)
    {
        if (builder.Services.Any(d => d.ServiceType == typeof(IIdentitySettings)) && builder.Configuration.GetValue(ApplyMigrationsKey, true))
            builder.Services.AddHostedService<ClientGrantMigrationHostedService>();
        return builder;
    }

    /// <summary>
    /// <c>UseRateLimiter</c>, plus the release of the limiters of the middleware when the application stops. The middleware creates them in its
    /// constructor with a replenishment timer that nobody disposes, and the static timer queue then keeps the whole host alive (its service
    /// provider, the Npgsql pools): a process that starts hosts one after another, such as a test suite, runs out of memory.
    /// </summary>
    private static void UseRateLimiterReleasingItsTimers(WebApplication app)
    {
        // The middleware is internal: built and invoked by reflection, exactly as UseRateLimiter does.
        var type = typeof(RateLimiterOptions).Assembly.GetType("Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware", throwOnError: true)!;
        ((IApplicationBuilder)app).Use(next =>
        {
            var middleware = ActivatorUtilities.CreateInstance(app.Services, type, next);
            app.Lifetime.ApplicationStopped.Register(() =>
            {
                foreach (var name in new[] { "_globalLimiter", "_endpointLimiter" })
                    (type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(middleware) as IDisposable)?.Dispose();
            });
            return (RequestDelegate)Delegate.CreateDelegate(typeof(RequestDelegate), middleware, type.GetMethod("Invoke")!);
        });
    }

    /// <summary>Maps the REST endpoints of Identity (issue 0021: setup). A no-op when the module is not registered.</summary>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null)
            return app;
        UseRateLimiterReleasingItsTimers(app); // registered together with the module (AddDeviceCloudRateLimiting)
        // OpenIddict answers /.well-known/* and /connect/revoke from the authentication middleware.
        // Liveness and readiness are anonymous and must answer without PostgreSQL: the OpenIddict handler of the
        // authentication middleware loads the persisted server keys on its first request.
        app.UseWhen(context => !context.Request.Path.StartsWithSegments("/health"), branch => branch.UseAuthentication());
        // UseAuthentication inside the branch does not mark the main pipeline, and WebApplication would then add its own.
        ((IApplicationBuilder)app).Properties["__AuthenticationMiddlewareSet"] = true;
        app.UseTokenKindRestriction(); // also on anonymous routes and on the ones that do not challenge through the Token scheme
        app.UseAuthorization();
        app.MapOpenIddictIdentityEndpoints(RateLimiting.TokenPolicy);
        app.MapSetupEndpoints();
        app.MapAuthEndpoints();
        app.MapUserAdminEndpoints();
        app.MapOAuthClientAdminEndpoints();
        app.MapInvitationEndpoints();
        app.MapTokenEndpoints();
        app.MapConnectionEndpoints();
        app.MapDeviceEndpoints();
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

/// <summary><c>grant_migration</c>: third-party Sessions issued before grants existed are closed before the Host serves.</summary>
internal sealed class ClientGrantMigrationHostedService(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RevokeSessionsWithoutGrant>().ExecuteAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
