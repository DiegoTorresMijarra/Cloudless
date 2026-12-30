using DeviceCloud.Authorization.Application.Groups;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Infrastructure.Events;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Infrastructure.Settings;
using Microsoft.Extensions.Options;
using DeviceCloud.Authorization.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    /// Registers the definitive <see cref="IAuthorizationService"/> (issue 0077) and its per-request cache. It needs <c>IStorageQueries</c>, <c>IIdentityQueries</c>,
    /// <c>IAuditLog</c> and <c>TimeProvider</c> from the Host, and the repositories of <c>AddAuthorizationPersistence</c>.
    /// </summary>
    public static IServiceCollection AddAuthorizationModule(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationRequestCache, AuthorizationRequestCache>();
        services.AddScoped<AuthorizationService>();
        services.AddScoped<IAuthorizationService>(sp => sp.GetRequiredService<AuthorizationService>());
        services.AddScoped<IAuthorizationQueries>(sp => sp.GetRequiredService<AuthorizationService>());
        services.AddScoped<IAdministrationScope, AdministrationScope>();
        services.AddScoped<ITokenScopeValidator, TokenScopeValidator>();
        services.AddScoped<AdminAssignmentService>();
        services.AddScoped<GroupService>();
        services.AddSingleton<DeviceCloud.Authorization.Application.Acl.AclMutationLimiter>();
        services.AddScoped<DeviceCloud.Authorization.Application.Acl.AclService>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Authorization.Application.Approvals.SetAceApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Authorization.Application.Approvals.RemoveAceApproval>();
        services.AddScoped<DeviceCloud.Authorization.Application.Acl.CheckAuthorizationRestSession>();
        services.AddScoped<DeviceCloud.Authorization.Application.Directory.DirectoryService>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserCreated>, UserCreatedHandler>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageEventHandler<DeviceCloud.Storage.Contracts.SpaceCreated>, SpaceCreatedHandler>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageEventHandler<DeviceCloud.Storage.Contracts.NodePurged>, NodePurgedHandler>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageEventHandler<DeviceCloud.Storage.Contracts.NodeMoved>, NodeMovedHandler>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageEventHandler<DeviceCloud.Storage.Contracts.SpaceDeleted>, SpaceDeletedHandler>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserRoleChanged>, UserRoleChangedHandler>();
        services.AddScoped<ReconcileAcl>();
        services.AddSingleton<ReconcileAclSchedule>();
        services.AddSingleton<IAuthorizationEventPublisher, InProcessAuthorizationEventPublisher>();
        services.TryAddSingleton<IAclMutationHook, NoAclMutationHook>();
        return services;
    }
}
