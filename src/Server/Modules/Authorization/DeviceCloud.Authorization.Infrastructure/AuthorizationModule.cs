using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Authorization.Infrastructure;

public static class AuthorizationModule
{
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
