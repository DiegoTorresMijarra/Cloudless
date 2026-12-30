using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>Identity does not expose the names of Tokens and clients yet: the use case then builds a generic label.</summary>
internal sealed class NoRequesterLabels : IRequesterLabelSource
{
    public Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>Stops the start when two operations share a name.</summary>
internal sealed class ApprovalOperationsStartupCheck(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ApprovalOperations>();
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class ApprovalsUseCases
{
    /// <summary>The use cases; they need the persistence of the module and the audit log.</summary>
    public static IServiceCollection AddApprovalsUseCases(this IServiceCollection services)
    {
        services.TryAddScoped<IRequesterLabelSource, NoRequesterLabels>();
        services.AddScoped<IApprovalsFacade, RequestApproval>();
        services.TryAddSingleton<IExecutionLog, LoggerExecutionLog>();
        services.AddScoped<IApprovalExecutor, ApprovalExecutor>();
        services.AddScoped<ApproveRequest>();
        services.AddScoped<RejectRequest>();
        services.AddScoped<ListApprovals>();
        services.AddScoped<GetApprovalSummaryCount>();
        services.AddScoped<GetApproval>();
        services.TryAddSingleton<IApprovalCursorProtector, DataProtectionApprovalCursors>();
        services.AddSingleton(new ApprovalsInstance(Guid.CreateVersion7()));
        return services;
    }
}

internal sealed class LoggerExecutionLog(ILogger<LoggerExecutionLog> logger) : IExecutionLog
{
    public void Warn(Guid approvalId, string operation, string problem, string? errorType = null) =>
        logger.LogWarning("Approval {ApprovalId} ({Operation}): {Problem} {ErrorType}", approvalId, operation, problem, errorType);
}
