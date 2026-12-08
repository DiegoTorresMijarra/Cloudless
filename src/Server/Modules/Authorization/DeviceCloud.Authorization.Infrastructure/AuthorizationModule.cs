using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Infrastructure.Settings;
using Microsoft.Extensions.Options;
using DeviceCloud.Authorization.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Authorization.Infrastructure;

public static class AuthorizationModule
{
    /// <summary>
    /// Registers the <c>Authorization</c> settings (authorization.md 9, issue 0076): validated when the Host starts, so a value out of range stops it
    /// with a message that names the setting. Needs no database.
    /// </summary>
    public static IServiceCollection AddAuthorizationSettings(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<AuthorizationOptions>, AuthorizationOptionsValidator>();
        services.AddOptions<AuthorizationOptions>().ValidateOnStart();
        services.AddSingleton<IAuthorizationSettings, Settings.AuthorizationSettings>();
        return services;
    }

    /// <summary>
    /// Registers the provisional policy of E2 behind <see cref="IAuthorizationService"/> (issue 0049). It needs <c>IStorageQueries</c> and
    /// <c>IIdentityQueries</c> from the Host. E3 (issue 0077) swaps the implementation without touching the callers.
    /// </summary>
    public static IServiceCollection AddAuthorizationModule(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationService, ProvisionalAuthorizationService>();
        return services;
    }
}
