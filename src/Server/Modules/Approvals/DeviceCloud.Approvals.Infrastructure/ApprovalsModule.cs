using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Infrastructure.Events;
using DeviceCloud.Approvals.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Approvals.Infrastructure;

public static class ApprovalsModule
{
    /// <summary>
    /// Registers the settings and the event publisher. The Host binds the <c>Approvals</c> section into
    /// <see cref="ApprovalsOptions"/>; the module validates it when the Host starts.
    /// </summary>
    public static IServiceCollection AddApprovalsModule(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<ApprovalsOptions>, ApprovalsOptionsValidator>();
        services.AddOptions<ApprovalsOptions>().ValidateOnStart();
        services.AddSingleton<IParamsHasher, CanonicalParamsHasher>();
        services.AddSingleton<IApprovalsSettings, ApprovalsSettingsProvider>();
        services.AddOptions<ConfirmationOptions>()
            .Validate(o => o.Lifetime >= TimeSpan.FromMinutes(1) && o.Lifetime <= TimeSpan.FromMinutes(30),
                "Mcp:Confirmation:Lifetime must be between 1 and 30 minutes.")
            .ValidateOnStart();
        services.AddScoped<IApprovalsEventPublisher, InProcessApprovalsEventPublisher>();
        services.AddScoped<ApprovalOperations>();
        services.AddHostedService<ApprovalOperationsStartupCheck>();
        return services;
    }
}
