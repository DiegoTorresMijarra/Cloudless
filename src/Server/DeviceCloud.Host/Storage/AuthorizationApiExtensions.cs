using DeviceCloud.Api.Audit;
using DeviceCloud.Api.Authorization;
using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Storage.Application.Authorization;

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
        // Issue 0217: the Node permissions API and "shared with me" are closed to Device Sessions.
        app.MapGroup("").RequireNotDeviceSession((services, principal, source, ct) =>
            services.GetRequiredService<CheckAuthorizationRestSession>().ExecuteAsync(principal, source, ct)).MapAclEndpoints();
        // "Shared with me" lists Nodes, so it is part of the Storage surface for the audit.
        app.MapDirectoryEndpoints(app.MapGroup("").RequireNotDeviceSession((services, principal, source, ct) =>
            services.GetRequiredService<CheckStorageRestSession>().ExecuteAsync(principal, source, ct)));
        app.MapAuditEndpoints();
        return app;
    }
}
