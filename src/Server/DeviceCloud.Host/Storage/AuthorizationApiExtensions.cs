using DeviceCloud.Api.Audit;
using DeviceCloud.Api.Authorization;

namespace DeviceCloud.Host.Storage;

public static class AuthorizationApiExtensions
{
    /// <summary>Maps the admin assignment endpoints (issue 0079). Like the Storage API, it does nothing without a database to run on.</summary>
    public static WebApplication MapAuthorizationApi(this WebApplication app)
    {
        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(StorageHostExtensions.ConnectionStringName)))
            return app;
        app.MapAdminAssignmentEndpoints();
        app.MapGroupEndpoints();
        app.MapAclEndpoints();
        app.MapDirectoryEndpoints();
        app.MapAuditEndpoints();
        return app;
    }
}
