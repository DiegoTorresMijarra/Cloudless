using DeviceCloud.Authorization.Infrastructure;

namespace DeviceCloud.Host.Storage;

public static class AuthorizationHostExtensions
{
    /// <summary>
    /// Registers <c>IAuthorizationService</c> (provisional policy of E2, issue 0049). Like Storage and Identity, only with
    /// <c>ConnectionStrings:DeviceCloud</c>: the policy reads the tree and the users.
    /// </summary>
    public static WebApplicationBuilder AddAuthorizationModule(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(StorageHostExtensions.ConnectionStringName)))
            return builder;
        builder.Services.AddAuthorizationModule();
        return builder;
    }
}
