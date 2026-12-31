using DeviceCloud.Settings.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.SecurityNotices;
using DeviceCloud.Identity.Application.Devices;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Reauthentication;
using DeviceCloud.Identity.Application.Queries;
using DeviceCloud.Identity.Application.Recovery;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Application.Setup;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Infrastructure.Events;
using DeviceCloud.Identity.Infrastructure.Setup;
using DeviceCloud.Identity.Infrastructure.Passwords;
using DeviceCloud.Identity.Infrastructure.Settings;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DeviceCloud.Identity.Infrastructure;

/// <summary>Persistence settings of the module. The connection string is the only mandatory value.</summary>
public sealed class IdentityPersistenceOptions
{
    public string ConnectionString { get; set; } = "";

    /// <summary>Apply pending migrations when the Host starts (local decision, issue 0017). Configuration key <c>Identity:ApplyMigrationsOnStartup</c>.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public static class IdentityModule
{
    /// <summary>Registers the <c>identity</c> schema context, the persistence ports and the migrator.</summary>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services,
        Action<IdentityPersistenceOptions> configure)
    {
        var options = new IdentityPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Identity: a PostgreSQL connection string is required.");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<IdentityDbContext>(o => o.UseNpgsql(options.ConnectionString,
            npgsql => npgsql.MigrationsHistoryTable(IdentityDbContext.MigrationsHistoryTable, IdentityDbContext.Schema)));
        services.AddSingleton<IdentityMigrator>();

        // Settings (issue 0019). The Host binds the "Identity" section into IdentityOptions (Configure<IdentityOptions>);
        // the module validates it when the Host starts. Argon2 parameters come from the same validated section.
        services.AddSingleton<IValidateOptions<IdentityOptions>, IdentityOptionsValidator>();
        services.AddOptions<IdentityOptions>().ValidateOnStart();
        services.AddSingleton<IIdentitySettings, IdentitySettings>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingCatalogContribution, IdentitySettingCatalog>());
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<IdentityOptions>>().Value.Argon2);
        services.AddSingleton<IPasswordHasher, Argon2idPasswordHasher>();
        services.AddSingleton<ICommonPasswordList>(_ => CommonPasswordList.LoadEmbedded());
        services.AddSingleton<IPasswordPolicyValidator, PasswordPolicyValidator>();

        // First-start wizard (issue 0021): the code lives in memory for the life of the process.
        services.AddSingleton<InstallationCodeStore>();
        services.AddSingleton<IInstallationCodeStore>(sp => sp.GetRequiredService<InstallationCodeStore>());
        services.TryAddSingleton<IInstallationCodeOutput, ConsoleInstallationCodeOutput>();
        services.AddScoped<GetSetupStatus>();
        services.AddScoped<CompleteSetup>();

        // Login and sessions (issue 0023). TimeProvider and IAuditLog come from the Host and the Audit module.
        services.AddScoped<AuthenticatePassword>();
        services.AddScoped<ValidateSession>();
        services.AddScoped<IssueDeviceLinkCode>();
        services.AddScoped<RedeemDeviceLinkCode>();
        services.AddScoped<CompleteDeviceLink>();
        services.AddScoped<ListDevices>();
        services.AddScoped<RenameDevice>();
        services.AddScoped<RevokeDevice>();
        services.AddScoped<ForceDeviceRelink>();
        services.AddScoped<ReleaseOwnDeviceCredential>();
        services.AddScoped<RevokeOwnDevice>();
        services.AddScoped<CheckOwnDeviceSession>();
        services.AddScoped<SignInWithPassword>();
        services.AddScoped<GetCurrentUser>();
        services.AddScoped<CheckInteractiveSession>();
        services.AddScoped<ListOwnSessions>();
        services.AddScoped<RevokeOwnSession>();
        services.AddScoped<Logout>();
        services.AddScoped<IIdentityGrantService, IdentityGrantService>();

        // Users and Invitations (issue 0025).
        services.AddScoped<InvitationIssuer>();
        services.AddScoped<CreateUser>();
        services.AddScoped<ReissueActivationInvitation>();
        services.AddScoped<InspectInvitation>();
        services.AddScoped<AcceptInvitation>();
        services.AddScoped<CheckGlobalRole>();

        // Administration of users (issue 0026) and the in-process publisher of Identity events.
        services.AddScoped<ListUsers>();
        services.AddScoped<GetUser>();
        services.AddScoped<UpdateUserProfile>();
        services.AddScoped<ChangeUserRole>();
        services.AddScoped<DeactivateUser>();
        services.AddScoped<ReactivateUser>();
        services.AddScoped<IIdentityEventPublisher, InProcessIdentityEventPublisher>();

        // Passwords and unlocking (issue 0027).
        services.AddScoped<ChangeOwnPassword>();
        services.AddScoped<IssuePasswordReset>();
        services.AddScoped<UnlockUser>();
        // Single unlocking operation and out-of-band recovery of a superadmin (issue 0040; only the command line of the Host runs RecoverAccess).
        services.AddScoped<AccountUnlock>();
        services.AddScoped<RecoverAccess>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserLockoutStore, UserLockoutStore>();
        services.AddScoped<IInstallationRepository, InstallationRepository>();
        services.AddScoped<IInvitationRepository, InvitationRepository>();
        services.AddScoped<ListSecurityNotices>();
        services.AddScoped<AcknowledgeSecurityNotice>();
        services.AddScoped<GetSecurityActivity>();
        services.AddScoped<IPasswordResetNoticeRepository, PasswordResetNoticeRepository>();
        services.AddScoped<IDeviceRepository, DeviceRepository>();
        services.AddScoped<IDeviceDirectory, DeviceRepository>();
        services.AddScoped<IIdentityQueries, IdentityQueries>();
        services.AddScoped<IDeviceLinkCodeRepository, DeviceLinkCodeRepository>();
        services.AddScoped<IReauthenticationProofRepository, ReauthenticationProofRepository>();
        services.AddScoped<Reauthenticate>();
        services.AddScoped<IReauthenticationVerifier, ReauthenticationVerifier>();
        services.AddSingleton<IIdentityMaintenanceLock, IdentityMaintenanceLock>();
        services.AddScoped<PurgeReauthenticationProofs>();
        services.AddScoped<ITokenStore, TokenStore>();
        services.AddScoped<IClientGrantRepository, ClientGrantRepository>();
        services.AddScoped<DeviceCloud.Identity.Application.Clients.RevokeClientGrant>();
        services.AddScoped<DeviceCloud.Identity.Application.Clients.RevokeSessionsWithoutGrant>();
        services.AddScoped<IUserDeactivationStore, UserDeactivationStore>();
        services.AddSingleton<ISecretGenerator, SecretGenerator>();
        services.AddScoped<RegisterOAuthClient>();
        services.AddScoped<RecordClientAuthenticationFailure>();
        services.AddScoped<UpdateOAuthClient>();
        services.AddScoped<DisableOAuthClient>();
        services.AddScoped<RotateOAuthClientSecret>();
        services.AddScoped<ListOAuthClients>();
        services.AddScoped<DescribeConsent>();
        services.AddScoped<GrantConsent>();
        services.AddScoped<ApproveClientGrant>();
        services.AddScoped<DeviceCloud.Identity.Application.Clients.ListConnections>();
        services.AddScoped<DeviceCloud.Identity.Application.Clients.UpdateConnection>();
        services.AddScoped<DeviceCloud.Identity.Application.Clients.RevokeConnection>();
        services.AddScoped<IssueToken>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Identity.Application.Approvals.IssueTokenApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Identity.Application.Approvals.ManageUserApproval>();
        services.AddScoped<ValidateToken>();
        services.AddScoped<ListTokens>();
        services.AddScoped<RevokeToken>();
        services.AddScoped<UpdateToken>();
        return services;
    }
}

/// <summary>Applies the module's migrations; connection problems fail with a message that says what to check.</summary>
public sealed class IdentityMigrator(IServiceScopeFactory scopes, IdentityPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Identity: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Identity:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}
